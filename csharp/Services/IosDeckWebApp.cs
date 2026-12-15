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
    --card: rgba(19, 21, 27, 0.80);
    --card-hi: rgba(30, 33, 42, 0.88);
    --rim: rgba(255, 255, 255, 0.085);
    --rim-hi: rgba(255, 255, 255, 0.18);
    --ink: #F5F7FA;
    --muted: rgba(210, 216, 228, 0.56);
    --emerald: #30D158;
    --amber: #FF9F0A;
    --danger: #FF453A;
    --blur: 28px;
    --safe-top: env(safe-area-inset-top, 10px);
    --safe-bot: env(safe-area-inset-bottom, 16px);
  }
  * { box-sizing: border-box; -webkit-tap-highlight-color: transparent; }
  html, body {
    margin: 0; padding: 0; width: 100%; height: 100%; overflow: hidden;
    background: radial-gradient(85% 45% at 50% -10%, rgba(255,255,255,0.045), transparent 65%), var(--bg);
    color: var(--ink);
    font-family: -apple-system, BlinkMacSystemFont, "SF Pro Display", "SF Pro Text", "Segoe UI", system-ui, sans-serif;
    overscroll-behavior: none;
    -webkit-font-smoothing: antialiased;
  }
  svg { display: block; flex-shrink: 0; }
  .shell {
    max-width: 960px; width: 100%; height: 100dvh; margin: 0 auto;
    display: flex; flex-direction: column; overflow: hidden;
  }
  .topbar {
    flex: 0 0 auto; z-index: 40; min-width: 0; max-width: calc(100% - 28px);
    display: flex; align-items: center; justify-content: space-between; gap: 10px;
    padding: 9px 13px;
    margin: max(10px, var(--safe-top)) 14px 8px;
    border-radius: 18px;
    background: rgba(14, 16, 22, 0.86);
    backdrop-filter: blur(var(--blur)); -webkit-backdrop-filter: blur(var(--blur));
    border: 0.5px solid var(--rim);
    box-shadow: inset 0 1px 0 rgba(255,255,255,0.10), 0 12px 32px rgba(0,0,0,0.55);
  }
  .brand-row { display: flex; align-items: center; gap: 10px; min-width: 0; flex: 1; }
  .brand-dot {
    width: 28px; height: 28px; border-radius: 9px; overflow: hidden; flex: 0 0 auto;
    border: 0.5px solid var(--rim-hi); background: #050608;
  }
  .brand-dot img { width: 100%; height: 100%; display: block; object-fit: cover; }
  .brand-meta { min-width: 0; flex: 1; }
  .brand-title { font-size: 14px; font-weight: 650; letter-spacing: -0.02em; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .brand-sub { font-size: 11px; color: var(--muted); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; font-variant-numeric: tabular-nums; }
  .status-pill {
    display: inline-flex; align-items: center; gap: 6px;
    padding: 5px 10px; border-radius: 999px; font-size: 11px; font-weight: 600;
    background: rgba(48, 209, 88, 0.12); border: 0.5px solid rgba(48, 209, 88, 0.30); color: #8EF5AA;
    white-space: nowrap; flex: 0 0 auto; font-variant-numeric: tabular-nums;
  }
  .status-pill.warn { background: rgba(255, 159, 10, 0.12); border-color: rgba(255, 159, 10, 0.32); color: #FFD07A; }
  .sdot { width: 6px; height: 6px; border-radius: 50%; background: currentColor; box-shadow: 0 0 8px currentColor; }

  .scroll-body {
    flex: 1 1 auto; min-height: 0; overflow-y: auto; overflow-x: hidden;
    -webkit-overflow-scrolling: touch; padding: 6px 14px 26px;
  }
  .scroll-body::-webkit-scrollbar { display: none; }

  .bento-grid { display: grid; grid-template-columns: minmax(0, 1fr); gap: 12px; width: 100%; }
  .bento-grid > * { min-width: 0; }
  @media (min-width: 740px) {
    .bento-grid.two { grid-template-columns: minmax(0, 1.08fr) minmax(0, 0.92fr); align-items: start; }
  }
  .card {
    position: relative; overflow: hidden; min-width: 0; max-width: 100%;
    background: linear-gradient(180deg, rgba(25, 28, 36, 0.80), rgba(15, 17, 22, 0.86));
    border: 0.5px solid var(--rim);
    border-radius: 22px;
    padding: 15px;
    backdrop-filter: blur(var(--blur)); -webkit-backdrop-filter: blur(var(--blur));
    box-shadow: inset 0 1px 0 rgba(255,255,255,0.12), 0 16px 36px rgba(0,0,0,0.42);
  }
  .card-hd { display: flex; align-items: center; justify-content: space-between; margin-bottom: 12px; gap: 8px; }
  .card-title { font-size: 11px; font-weight: 700; text-transform: uppercase; letter-spacing: 0.08em; color: var(--muted); }
  .tab-pane { display: none; }
  .tab-pane.active { display: block; animation: fadeUp .16s ease-out; }
  @keyframes fadeUp { from { opacity: 0; transform: translateY(5px); } to { opacity: 1; transform: none; } }

  .np-glow {
    position: absolute; inset: -30px; z-index: 0; pointer-events: none;
    background-size: cover; background-position: center;
    filter: blur(42px) saturate(1.45); opacity: 0.24; transition: opacity .35s ease;
  }
  .np-body { position: relative; z-index: 1; }
  .np-wrap { display: flex; gap: 14px; align-items: center; }
  .np-art {
    width: 72px; height: 72px; border-radius: 16px; overflow: hidden; flex: 0 0 auto;
    background: rgba(255,255,255,0.06); border: 0.5px solid var(--rim-hi);
    display: flex; align-items: center; justify-content: center; color: var(--muted);
    box-shadow: 0 10px 24px rgba(0,0,0,0.45);
  }
  .np-art img { width: 100%; height: 100%; object-fit: cover; display: block; }
  .np-info { min-width: 0; flex: 1; }
  .np-track { font-size: 16px; font-weight: 700; letter-spacing: -0.02em; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .np-artist { font-size: 13px; color: var(--muted); margin-top: 2px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .np-lyric { font-size: 12px; color: rgba(255,255,255,0.88); margin-top: 6px; font-weight: 500; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .media-ctrls { display: flex; align-items: center; justify-content: center; gap: 14px; margin: 14px 0 10px; }
  .icon-btn {
    border: 0.5px solid var(--rim); background: rgba(255,255,255,0.075); color: var(--ink);
    width: 44px; height: 44px; border-radius: 50%;
    display: inline-flex; align-items: center; justify-content: center; cursor: pointer;
    transition: transform .1s ease, background .15s ease;
  }
  .icon-btn:active { transform: scale(0.92); background: rgba(255,255,255,0.16); }
  .icon-btn.primary { width: 54px; height: 54px; background: #F7F8FA; color: #050608; border-color: transparent; box-shadow: 0 6px 20px rgba(0,0,0,0.4); }
  .icon-btn.muted-on { background: rgba(255,69,58,0.18); border-color: rgba(255,69,58,0.42); color: #FF7B73; }

  .slider-row { display: flex; align-items: center; gap: 10px; margin-top: 10px; font-size: 12px; color: var(--muted); }
  input[type=range].sleek-range {
    -webkit-appearance: none; appearance: none;
    flex: 1; height: 6px; border-radius: 999px; background: rgba(255,255,255,0.14);
    outline: none; touch-action: none;
  }
  input[type=range].sleek-range::-webkit-slider-thumb {
    -webkit-appearance: none; appearance: none;
    width: 18px; height: 18px; border-radius: 50%; background: #FFFFFF;
    box-shadow: 0 2px 8px rgba(0,0,0,0.45); border: none;
  }

  .chip-strip { display: flex; gap: 7px; flex-wrap: wrap; margin-top: 11px; }
  .chip {
    display: inline-flex; align-items: center; gap: 6px;
    padding: 7px 12px; border-radius: 999px; font-size: 12px; font-weight: 600;
    border: 0.5px solid var(--rim); background: rgba(255,255,255,0.055); color: var(--muted);
    cursor: pointer; transition: all .14s ease; white-space: nowrap;
  }
  .chip.active { background: rgba(255,255,255,0.16); border-color: rgba(255,255,255,0.28); color: #FFFFFF; }
  .chip.danger-on { background: rgba(255,69,58,0.18); border-color: rgba(255,69,58,0.40); color: #FF8A82; }
  .chip:active { transform: scale(0.95); }

  .macro-grid { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 8px; width: 100%; }
  .macro-btn {
    display: flex; flex-direction: column; align-items: flex-start; justify-content: space-between;
    min-width: 0; overflow: hidden;
    min-height: 70px; padding: 10px 9px; border-radius: 17px;
    border: 0.5px solid var(--rim); background: rgba(255,255,255,0.055); color: var(--ink);
    cursor: pointer; text-align: left; font-size: 12px; font-weight: 600;
    transition: transform .1s ease, background .15s ease;
  }
  .macro-btn > div { min-width: 0; width: 100%; }
  .macro-top { display: flex; align-items: center; justify-content: space-between; width: 100%; color: var(--ink); }
  .macro-lbl { font-size: 12px; font-weight: 650; letter-spacing: -0.01em; margin-top: 8px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; max-width: 100%; }
  .macro-btn:active { transform: scale(0.95); background: rgba(255,255,255,0.13); }
  .macro-btn.danger-tile { background: rgba(255,69,58,0.08); border-color: rgba(255,69,58,0.24); }
  .macro-btn.danger-tile .macro-top { color: #FF7B73; }
  .macro-btn.amber-tile { background: rgba(255,159,10,0.08); border-color: rgba(255,159,10,0.22); }
  .macro-btn.amber-tile .macro-top { color: #FFB84D; }
  .macro-btn.warn-on { background: rgba(255,69,58,0.16); border-color: rgba(255,69,58,0.38); }
  .macro-btn.warn-on .macro-top { color: #FF8A82; }
  .sub { font-size: 10.5px; color: var(--muted); font-weight: 500; margin-top: 1px; white-space: nowrap; }

  .telemetry-bar {
    display: flex; align-items: center; justify-content: space-between;
    margin-top: 12px; padding-top: 11px; border-top: 0.5px solid rgba(255,255,255,0.08);
  }
  .tel-item { flex: 1; text-align: center; }
  .tel-k { font-size: 10px; color: var(--muted); text-transform: uppercase; letter-spacing: 0.08em; }
  .tel-v { font-size: 15px; font-weight: 700; margin-top: 2px; font-variant-numeric: tabular-nums; }

  .cc-grid { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; margin-bottom: 12px; }
  .cc-pill {
    position: relative; height: 158px; border-radius: 26px; overflow: hidden;
    background: rgba(255,255,255,0.07); border: 0.5px solid var(--rim);
    box-shadow: inset 0 1px 0 rgba(255,255,255,0.10);
    touch-action: none; user-select: none; -webkit-user-select: none; cursor: ns-resize;
  }
  .cc-pill.disabled { opacity: 0.45; cursor: not-allowed; }
  .cc-fill {
    position: absolute; left: 0; right: 0; bottom: 0; height: 50%;
    background: rgba(246, 248, 252, 0.94); transition: height 45ms linear; pointer-events: none;
  }
  .cc-meta {
    position: relative; z-index: 2; height: 100%;
    display: flex; flex-direction: column; justify-content: space-between; align-items: center;
    padding: 13px 10px 14px; pointer-events: none; mix-blend-mode: difference; color: #FFFFFF;
  }
  .cc-lbl { font-size: 11px; font-weight: 700; text-transform: uppercase; letter-spacing: 0.08em; opacity: 0.85; }
  .cc-val { font-size: 13px; font-weight: 700; font-variant-numeric: tabular-nums; margin-top: 2px; }

  .pad-bar { display: flex; align-items: center; justify-content: space-between; gap: 6px; margin-bottom: 10px; flex-wrap: wrap; }
  .pad-surface {
    position: relative; width: 100%; height: min(56vh, 430px); min-height: 280px;
    border-radius: 24px;
    background-color: #08090D;
    background-image: radial-gradient(circle, rgba(255,255,255,0.09) 1px, transparent 1px);
    background-size: 22px 22px;
    border: 0.5px solid var(--rim-hi);
    box-shadow: inset 0 1px 0 rgba(255,255,255,0.09), inset 0 0 60px rgba(0,0,0,0.60);
    touch-action: none; overscroll-behavior: none; user-select: none; -webkit-user-select: none;
    display: flex; align-items: center; justify-content: center; overflow: hidden;
  }
  .pad-hint { text-align: center; pointer-events: none; padding: 18px; color: var(--muted); font-size: 12px; line-height: 1.55; background: radial-gradient(circle, rgba(8,9,13,0.92), transparent 72%); }
  .pad-hint strong { color: var(--ink); display: block; font-size: 13.5px; font-weight: 650; margin-bottom: 4px; letter-spacing: -0.01em; }
  .pad-ripple {
    position: absolute; width: 42px; height: 42px; border-radius: 50%; pointer-events: none;
    border: 1.5px solid rgba(255,255,255,0.75); transform: translate(-50%,-50%) scale(0.4); opacity: 0.85;
    animation: rip .35s ease-out forwards;
  }
  @keyframes rip { to { transform: translate(-50%,-50%) scale(1.85); opacity: 0; } }
  .pad-paddles { display: grid; grid-template-columns: 1.4fr 0.65fr 1.4fr; gap: 9px; margin-top: 10px; }
  .paddle {
    height: 46px; border-radius: 15px; border: 0.5px solid var(--rim); background: rgba(255,255,255,0.065);
    color: var(--ink); font-size: 12.5px; font-weight: 600; cursor: pointer; touch-action: manipulation;
  }
  .paddle:active { background: rgba(255,255,255,0.18); transform: scale(0.97); }
  .kbd-drawer {
    margin-top: 10px; display: none; flex-direction: column; gap: 9px;
    background: rgba(255,255,255,0.04); border: 0.5px solid var(--rim); border-radius: 18px; padding: 12px;
  }
  .kbd-drawer.open { display: flex; }
  .kbd-keys { display: flex; flex-wrap: wrap; gap: 6px; }
  .kbtn {
    display: inline-flex; align-items: center; gap: 5px;
    padding: 8px 11px; border-radius: 10px; border: 0.5px solid var(--rim); background: rgba(255,255,255,0.075);
    color: var(--ink); font-size: 12px; font-weight: 600; cursor: pointer;
  }
  .kbtn:active { background: rgba(255,255,255,0.20); transform: scale(0.95); }
  .text-bar { display: flex; gap: 8px; }
  .text-in {
    flex: 1; padding: 10px 13px; border-radius: 12px; border: 0.5px solid var(--rim-hi);
    background: rgba(5,6,8,0.65); color: var(--ink); font-size: 14px; outline: none;
  }
  .btn-solid {
    padding: 10px 15px; border-radius: 12px; border: none; background: #F5F7FA; color: #050608;
    font-size: 13px; font-weight: 700; cursor: pointer; white-space: nowrap; text-decoration: none;
    display: inline-flex; align-items: center; justify-content: center;
  }
  .btn-ghost {
    padding: 10px 15px; border-radius: 12px; border: 0.5px solid var(--rim-hi);
    background: rgba(255,255,255,0.10); color: #FFFFFF; font-size: 13px; font-weight: 650;
    cursor: pointer; white-space: nowrap;
  }
  .btn-ghost:active, .btn-solid:active { transform: scale(0.96); }

  .list-col { display: flex; flex-direction: column; gap: 8px; }
  .item-row {
    display: flex; align-items: center; justify-content: space-between; gap: 10px;
    padding: 10px 12px; border-radius: 14px; background: rgba(255,255,255,0.045); border: 0.5px solid var(--rim);
  }
  .item-main { min-width: 0; flex: 1; }
  .item-txt { font-size: 13px; font-weight: 500; word-break: break-word; }
  .item-sub { font-size: 11px; color: var(--muted); margin-top: 2px; }
  .mini-act {
    padding: 7px 11px; border-radius: 10px; border: 0.5px solid var(--rim); background: rgba(255,255,255,0.08);
    color: var(--ink); font-size: 11px; font-weight: 650; text-decoration: none; cursor: pointer; flex: 0 0 auto; white-space: nowrap;
  }
  .thumb-sm { width: 42px; height: 42px; border-radius: 10px; object-fit: cover; flex: 0 0 auto; border: 0.5px solid var(--rim); }

  .dock-wrap {
    flex: 0 0 auto; z-index: 50; display: flex; justify-content: center;
    padding: 7px 12px max(12px, var(--safe-bot));
    background: rgba(9, 10, 14, 0.94);
    backdrop-filter: blur(28px); -webkit-backdrop-filter: blur(28px);
    border-top: 0.5px solid rgba(255,255,255,0.085);
  }
  .dock {
    display: grid; grid-template-columns: repeat(4, minmax(0, 1fr)); gap: 4px;
    width: 100%; max-width: 440px; min-width: 0; padding: 3px;
    border-radius: 20px;
    background: rgba(255,255,255,0.035); border: 0.5px solid rgba(255,255,255,0.075);
  }
  .dock-btn {
    border: none; background: transparent; color: var(--muted); border-radius: 16px;
    min-width: 0; padding: 7px 4px; font-size: 10.5px; font-weight: 600; cursor: pointer;
    display: flex; flex-direction: column; align-items: center; gap: 3px; white-space: nowrap;
    transition: background .15s ease, color .15s ease;
  }
  .dock-btn.active { background: rgba(255,255,255,0.12); color: #FFFFFF; box-shadow: inset 0 1px 0 rgba(255,255,255,0.14); }

  .toast {
    position: fixed; left: 50%; top: calc(var(--safe-top) + 62px); transform: translateX(-50%);
    z-index: 95; padding: 8px 16px; border-radius: 999px;
    background: rgba(20, 23, 30, 0.96); border: 0.5px solid var(--rim-hi); color: var(--ink);
    font-size: 12px; font-weight: 600; display: none; box-shadow: 0 12px 28px rgba(0,0,0,0.65); white-space: nowrap;
  }
  .modal-bg {
    position: fixed; inset: 0; z-index: 100; background: rgba(0,0,0,0.80);
    backdrop-filter: blur(14px); -webkit-backdrop-filter: blur(14px);
    display: none; align-items: center; justify-content: center; padding: 18px;
  }
  .modal-card {
    width: 100%; max-width: 560px; background: #0E1016; border: 0.5px solid var(--rim-hi);
    border-radius: 24px; padding: 16px; text-align: center;
  }
  .modal-card img { width: 100%; max-height: 62vh; object-fit: contain; border-radius: 14px; border: 0.5px solid var(--rim); }

  .sheet-bg {
    position: fixed; inset: 0; z-index: 110; background: rgba(0,0,0,0.68);
    backdrop-filter: blur(10px); -webkit-backdrop-filter: blur(10px);
    display: none; align-items: flex-end; justify-content: center; padding: 14px 14px max(18px, var(--safe-bot));
  }
  .sheet-bg.open { display: flex; animation: fadeUp .16s ease-out; }
  .sheet-box { width: 100%; max-width: 440px; display: flex; flex-direction: column; gap: 9px; }
  .sheet-card {
    background: rgba(24, 27, 35, 0.96); border: 0.5px solid var(--rim-hi);
    border-radius: 22px; padding: 16px; text-align: center;
    box-shadow: 0 18px 40px rgba(0,0,0,0.65);
  }
  .sheet-title { font-size: 16px; font-weight: 700; letter-spacing: -0.02em; }
  .sheet-sub { font-size: 12.5px; color: var(--muted); margin-top: 4px; margin-bottom: 14px; line-height: 1.4; }
  .sheet-confirm {
    width: 100%; padding: 13px; border-radius: 14px; border: none;
    background: var(--danger); color: #FFFFFF; font-size: 14.5px; font-weight: 700; cursor: pointer;
  }
  .sheet-confirm.amber { background: var(--amber); color: #050608; }
  .sheet-cancel {
    width: 100%; padding: 13px; border-radius: 18px; border: 0.5px solid var(--rim-hi);
    background: rgba(24, 27, 35, 0.96); color: var(--ink); font-size: 14.5px; font-weight: 650; cursor: pointer;
  }
</style>
</head>
<body>
<div id="toast" class="toast"></div>
<div id="shotModal" class="modal-bg" onclick="if(event.target===this)this.style.display='none'">
  <div class="modal-card">
    <div class="card-hd"><span class="card-title">PC Screenshot</span><button class="mini-act" onclick="document.getElementById('shotModal').style.display='none'">Close</button></div>
    <img id="shotImg" src="" alt="PC Screenshot">
    <div style="display:flex;gap:8px;justify-content:center;margin-top:12px;">
      <a id="shotDl" class="btn-solid" download="meniq-screen.jpg" href="#">Save Photo</a>
      <button class="btn-ghost" onclick="copyShotImg()">Copy Image</button>
    </div>
  </div>
</div>

<div id="confirmSheet" class="sheet-bg" onclick="if(event.target===this)closeSheet()">
  <div class="sheet-box">
    <div class="sheet-card">
      <div id="sheetTitle" class="sheet-title">Confirm Action</div>
      <div id="sheetSub" class="sheet-sub">This runs immediately on your connected PC.</div>
      <button id="sheetConfirmBtn" class="sheet-confirm" onclick="runSheetAction()">Confirm</button>
    </div>
    <button class="sheet-cancel" onclick="closeSheet()">Cancel</button>
  </div>
</div>

<div class="shell">
  <header class="topbar">
    <div class="brand-row">
      <div class="brand-dot"><img src="/icons/icon-192.png?v=meniq4" alt="meniq"></div>
      <div class="brand-meta">
        <div class="brand-title">meniq Link <span style="font-weight:500;color:var(--muted);font-size:12px;">&middot; {{safePc}}</span></div>
        <div id="subMeta" class="brand-sub">Connecting...</div>
      </div>
    </div>
    <div id="connPill" class="status-pill warn"><span class="sdot"></span><span id="connTxt">Syncing</span></div>
  </header>

  <div class="scroll-body">
  <div id="relinkCard" class="card" style="display:none;margin-bottom:12px;border-color:rgba(255,159,10,0.38);">
    <div class="card-hd">
      <span class="card-title" style="color:#FFB84D;">Re-link PC Required</span>
      <span class="brand-sub">Token rotated or session cleared</span>
    </div>
    <p style="margin:0 0 10px;font-size:12px;color:var(--muted);line-height:1.45;">
      Enter the 6-digit PIN from your PC Notch &rarr; Phone tab, or scan the QR code again in Safari.
    </p>
    <div class="text-bar">
      <input id="pinInput" class="text-in" type="tel" inputmode="numeric" maxlength="6" placeholder="6-digit PIN" onkeydown="if(event.key==='Enter'){submitRelinkPin();}">
      <button class="btn-solid" onclick="submitRelinkPin()">Pair PC</button>
    </div>
    <div id="pinErr" style="display:none;margin-top:8px;font-size:11px;color:#FF7B73;"></div>
  </div>

  <section id="tab-deck" class="tab-pane active">
    <div class="bento-grid two">
      <div class="card">
        <div id="npGlow" class="np-glow"></div>
        <div class="np-body">
          <div class="card-hd"><span class="card-title">Now Playing</span><span id="npApp" class="brand-sub">Media</span></div>
          <div class="np-wrap">
            <div id="npArt" class="np-art">
              <svg width="26" height="26" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"><path d="M9 18V5l12-2v13"/><circle cx="6" cy="18" r="3"/><circle cx="18" cy="16" r="3"/></svg>
            </div>
            <div class="np-info">
              <div id="npTitle" class="np-track">Nothing Playing</div>
              <div id="npArtist" class="np-artist">Start playback on PC</div>
              <div id="npLyric" class="np-lyric"></div>
            </div>
          </div>
          <div class="media-ctrls">
            <button class="icon-btn" aria-label="Previous" onclick="act('prev')">
              <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.85" stroke-linecap="round" stroke-linejoin="round"><polygon points="19 20 9 12 19 4 19 20"/><line x1="5" y1="19" x2="5" y2="5"/></svg>
            </button>
            <button id="playBtn" class="icon-btn primary" aria-label="Play or Pause" onclick="act('playpause')">
              <svg width="20" height="20" viewBox="0 0 24 24" fill="currentColor"><polygon points="6 4 20 12 6 20 6 4"/></svg>
            </button>
            <button class="icon-btn" aria-label="Next" onclick="act('next')">
              <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.85" stroke-linecap="round" stroke-linejoin="round"><polygon points="5 4 15 12 5 20 5 4"/><line x1="19" y1="5" x2="19" y2="19"/></svg>
            </button>
            <button id="muteOutBtn" class="icon-btn" aria-label="Mute Audio" onclick="act('mute_out')">
              <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><path d="M15.54 8.46a5 5 0 0 1 0 7.07"/><path d="M19.07 4.93a10 10 0 0 1 0 14.14"/></svg>
            </button>
          </div>
          <div class="slider-row">
            <span>Volume</span>
            <input id="volSlider" class="sleek-range" type="range" min="0" max="100" value="50" oninput="setVol(this.value)">
            <span id="volNum" style="width:36px;text-align:right;font-variant-numeric:tabular-nums;">50%</span>
          </div>
          <div id="audioDevChips" class="chip-strip"></div>
        </div>
      </div>

      <div class="card">
        <div class="card-hd"><span class="card-title">Quick Remote</span><span id="micBadge" class="brand-sub">Mic Live</span></div>
        <div class="macro-grid">
          <button class="macro-btn" onclick="captureShot()">
            <div class="macro-top"><svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"><path d="M14.5 4h-5L7 7H4a2 2 0 0 0-2 2v9a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2V9a2 2 0 0 0-2-2h-3l-2.5-3z"/><circle cx="12" cy="13" r="3"/></svg></div>
            <div><div class="macro-lbl">Screenshot</div><div class="sub">Save to phone</div></div>
          </button>
          <button id="deckMicTile" class="macro-btn" onclick="act('mute_mic')">
            <div id="micTileIco" class="macro-top"><svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"><path d="M12 2a3 3 0 0 0-3 3v7a3 3 0 0 0 6 0V5a3 3 0 0 0-3-3z"/><path d="M19 10v2a7 7 0 0 1-14 0v-2"/><line x1="12" y1="19" x2="12" y2="22"/></svg></div>
            <div><div id="micBtnLbl" class="macro-lbl">Mic</div><div class="sub">Mute toggle</div></div>
          </button>
          <button class="macro-btn" onclick="pwrCmd('display_off')">
            <div class="macro-top"><svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"><rect x="2" y="3" width="20" height="14" rx="2"/><line x1="8" y1="21" x2="16" y2="21"/><line x1="12" y1="17" x2="12" y2="21"/></svg></div>
            <div><div class="macro-lbl">Display Off</div><div class="sub">Keep audio</div></div>
          </button>
          <button class="macro-btn" onclick="act('power_lock')">
            <div class="macro-top"><svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"><rect x="3" y="11" width="18" height="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg></div>
            <div><div class="macro-lbl">Lock PC</div><div class="sub">Windows lock</div></div>
          </button>
          <button class="macro-btn" onclick="switchTab('ctrl',document.querySelectorAll('.dock-btn')[3])">
            <div class="macro-top"><svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"><line x1="4" y1="21" x2="4" y2="14"/><line x1="4" y1="10" x2="4" y2="3"/><line x1="12" y1="21" x2="12" y2="12"/><line x1="12" y1="8" x2="12" y2="3"/><line x1="20" y1="21" x2="20" y2="16"/><line x1="20" y1="12" x2="20" y2="3"/><line x1="1" y1="14" x2="7" y2="14"/><line x1="9" y1="8" x2="15" y2="8"/><line x1="17" y1="16" x2="23" y2="16"/></svg></div>
            <div><div class="macro-lbl">Controls</div><div class="sub">Power &amp; sliders</div></div>
          </button>
          <button class="macro-btn" onclick="act('clean_ram')">
            <div class="macro-top"><svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"><polygon points="13 2 3 14 12 14 11 22 21 10 12 10 13 2"/></svg></div>
            <div><div class="macro-lbl">Free RAM</div><div class="sub">Trim memory</div></div>
          </button>
        </div>
        <div class="telemetry-bar">
          <div class="tel-item"><div class="tel-k">CPU</div><div id="stCpu" class="tel-v">0%</div></div>
          <div class="tel-item"><div class="tel-k">GPU</div><div id="stGpu" class="tel-v">0%</div></div>
          <div class="tel-item"><div class="tel-k">RAM</div><div id="stRam" class="tel-v">0%</div></div>
        </div>
        <div id="appSlots" class="chip-strip"></div>
      </div>
    </div>
  </section>

  <section id="tab-pad" class="tab-pane">
    <div class="card">
      <div class="pad-bar">
        <div style="display:flex;gap:6px;flex-wrap:wrap;">
          <button id="invScrollBtn" class="chip" onclick="toggleInvertScroll()">Invert Scroll: OFF</button>
          <button id="sensBtn" class="chip active" onclick="cycleSens()">Speed: 1.4x</button>
          <button id="kbdToggleBtn" class="chip" onclick="toggleKbd()">Keyboard</button>
        </div>
        <span class="brand-sub">2-finger tap Right Click &middot; 3-finger swipe Alt+Tab</span>
      </div>
      <div id="padSurface" class="pad-surface">
        <div class="pad-hint">
          <strong>Precision Glass Trackpad</strong>
          1-finger move, tap, or double-tap drag<br>
          2-finger inertial scroll &amp; pinch zoom<br>
          3-finger swipe Alt+Tab &middot; up Task View
        </div>
      </div>
      <div class="pad-paddles">
        <button class="paddle" onclick="sendPad('lclick')">Left Click</button>
        <button class="paddle" onclick="sendPad('mclick')">Middle</button>
        <button class="paddle" onclick="sendPad('rclick')">Right Click</button>
      </div>
      <div id="kbdDrawer" class="kbd-drawer">
        <div class="kbd-keys">
          <button class="kbtn" onclick="sendPad('key',0,0,'esc')">Esc</button>
          <button class="kbtn" onclick="sendPad('key',0,0,'tab')">Tab</button>
          <button class="kbtn" onclick="sendPad('key',0,0,'ctrl_c')">Ctrl+C</button>
          <button class="kbtn" onclick="sendPad('key',0,0,'ctrl_v')">Ctrl+V</button>
          <button class="kbtn" onclick="sendPad('key',0,0,'ctrl_z')">Ctrl+Z</button>
          <button class="kbtn" onclick="sendPad('key',0,0,'win')">Win</button>
          <button class="kbtn" onclick="sendPad('key',0,0,'enter')">Enter</button>
          <button class="kbtn" aria-label="Backspace" onclick="sendPad('key',0,0,'backspace')">
            <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M21 4H8l-7 8 7 8h13a2 2 0 0 0 2-2V6a2 2 0 0 0-2-2z"/><line x1="18" y1="9" x2="12" y2="15"/><line x1="12" y1="9" x2="18" y2="15"/></svg>
          </button>
        </div>
        <div class="text-bar">
          <input id="padTypeIn" class="text-in" type="text" placeholder="Type directly on laptop..." onkeydown="if(event.key==='Enter'){sendTypedText();}">
          <button class="btn-solid" onclick="sendTypedText()">Send</button>
        </div>
      </div>
    </div>
  </section>

  <section id="tab-clip" class="tab-pane">
    <div class="bento-grid two">
      <div class="card">
        <div class="card-hd">
          <span class="card-title">Clipboard Bridge</span>
          <button id="autoPastePill" class="chip active" onclick="toggleAutoPaste()">Auto-Paste Ctrl+V: ON</button>
        </div>
        <div style="display:flex;gap:8px;flex-wrap:wrap;margin-bottom:10px;">
          <button class="btn-solid" style="flex:1" onclick="pasteFromIphone()">Paste from iPhone</button>
          <button class="mini-act" onclick="copyShortcutUrl()">Back-Tap URL</button>
        </div>
        <div class="text-bar" style="margin-bottom:12px;">
          <input id="clipInput" class="text-in" type="text" placeholder="Paste text or photo here..." onpaste="handleDirectPaste(event)">
          <button class="btn-ghost" onclick="sendManualClip()">Send</button>
        </div>
        <div id="clipList" class="list-col"></div>
      </div>

      <div class="card">
        <div class="card-hd">
          <span class="card-title">File Shelf Drops</span>
          <button class="mini-act" onclick="document.getElementById('filePick').click()">+ Send Files</button>
        </div>
        <input id="filePick" type="file" multiple style="display:none" onchange="uploadPickedFiles(this.files)">
        <div id="upStatus" class="brand-sub" style="margin-bottom:8px;display:none;"></div>
        <div id="shelfList" class="list-col"></div>
      </div>
    </div>
  </section>

  <section id="tab-ctrl" class="tab-pane">
    <div class="bento-grid two">
      <div class="card">
        <div class="card-hd">
          <span class="card-title">Levels &amp; Audio</span>
          <button id="dndToggleBtn" class="chip" onclick="toggleDnd()">DND: OFF</button>
        </div>
        <div class="cc-grid">
          <div id="ccBrightPill" class="cc-pill">
            <div id="ccBrightFill" class="cc-fill" style="height:80%"></div>
            <div class="cc-meta">
              <div class="cc-lbl">Display</div>
              <div style="display:flex;flex-direction:column;align-items:center;gap:4px;">
                <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="4"/><path d="M12 2v2"/><path d="M12 20v2"/><path d="m4.93 4.93 1.41 1.41"/><path d="m17.66 17.66 1.41 1.41"/><path d="M2 12h2"/><path d="M20 12h2"/><path d="m6.34 17.66-1.41 1.41"/><path d="m19.07 4.93-1.41 1.41"/></svg>
                <div id="brightNum" class="cc-val">80%</div>
              </div>
            </div>
            <input id="brightSlider" type="range" min="0" max="100" value="80" style="display:none">
          </div>
          <div id="ccVolPill" class="cc-pill">
            <div id="ccVolFill" class="cc-fill" style="height:50%"></div>
            <div class="cc-meta">
              <div class="cc-lbl">Master</div>
              <div style="display:flex;flex-direction:column;align-items:center;gap:4px;">
                <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><path d="M15.54 8.46a5 5 0 0 1 0 7.07"/><path d="M19.07 4.93a10 10 0 0 1 0 14.14"/></svg>
                <div id="ctrlVolNum" class="cc-val">50%</div>
              </div>
            </div>
            <input id="ctrlVolSlider" type="range" min="0" max="100" value="50" style="display:none">
          </div>
        </div>
        <div id="brightNote" class="brand-sub" style="margin-bottom:10px;">Laptop panel WMI brightness</div>
        <div class="chip-strip" style="margin-top:0;margin-bottom:10px;">
          <button id="ctrlMuteBtn" class="chip" onclick="act('mute_out')">Speaker On</button>
          <button id="ctrlMicBtn" class="chip" onclick="act('mute_mic')">Mic Live</button>
        </div>
        <div id="ctrlAudioDevs" class="chip-strip" style="margin-bottom:10px;"></div>
        <div id="mixerList" class="list-col"></div>
      </div>

      <div class="card">
        <div class="card-hd">
          <span class="card-title">Power &amp; Session Guard</span>
          <span id="pwrTimerBadge" class="brand-sub">Timer Off</span>
        </div>
        <div class="macro-grid" style="margin-bottom:12px;">
          <button class="macro-btn" onclick="pwrCmd('lock')">
            <div class="macro-top"><svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"><rect x="3" y="11" width="18" height="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg></div>
            <div><div class="macro-lbl">Lock PC</div><div class="sub">Instant</div></div>
          </button>
          <button class="macro-btn" onclick="pwrCmd('display_off')">
            <div class="macro-top"><svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"><rect x="2" y="3" width="20" height="14" rx="2"/><line x1="8" y1="21" x2="16" y2="21"/><line x1="12" y1="17" x2="12" y2="21"/></svg></div>
            <div><div class="macro-lbl">Display Off</div><div class="sub">Keep audio</div></div>
          </button>
          <button class="macro-btn amber-tile" onclick="openPowerSheet('sleep','Put PC to Sleep?','Suspends your session cleanly to RAM while saving open apps.',true)">
            <div class="macro-top"><svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"><path d="M21 12.79A9 9 0 1 1 11.21 3 7 7 0 0 0 21 12.79z"/></svg></div>
            <div><div class="macro-lbl">Sleep</div><div class="sub">Confirm</div></div>
          </button>
          <button class="macro-btn amber-tile" onclick="openPowerSheet('restart','Restart PC?','Closes running apps and reboots Windows.',true)">
            <div class="macro-top"><svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"><path d="M21 2v6h-6"/><path d="M21 13a9 9 0 1 1-3-7.7L21 8"/></svg></div>
            <div><div class="macro-lbl">Restart</div><div class="sub">Confirm</div></div>
          </button>
          <button class="macro-btn danger-tile" onclick="openPowerSheet('shutdown','Shut Down PC?','Turns off your PC completely. Remote access stops until powered back on.',false)">
            <div class="macro-top"><svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"><path d="M18.36 6.64a9 9 0 1 1-12.73 0"/><line x1="12" y1="2" x2="12" y2="12"/></svg></div>
            <div><div class="macro-lbl">Shut Down</div><div class="sub">Confirm</div></div>
          </button>
          <button class="macro-btn" onclick="captureShot()">
            <div class="macro-top"><svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"><path d="M14.5 4h-5L7 7H4a2 2 0 0 0-2 2v9a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2V9a2 2 0 0 0-2-2h-3l-2.5-3z"/><circle cx="12" cy="13" r="3"/></svg></div>
            <div><div class="macro-lbl">Screenshot</div><div class="sub">View &amp; save</div></div>
          </button>
        </div>
        <div class="card-hd" style="margin-top:4px;margin-bottom:6px;">
          <span class="card-title">Sleep / Shutdown Timer</span>
          <button id="timerModeBtn" class="chip active" onclick="toggleTimerMode()">Action: Sleep</button>
        </div>
        <div class="chip-strip">
          <button class="chip" onclick="setPwrTimer(15)">15m</button>
          <button class="chip" onclick="setPwrTimer(30)">30m</button>
          <button class="chip" onclick="setPwrTimer(60)">1h</button>
          <button class="chip" onclick="setPwrTimer(120)">2h</button>
          <button class="chip" onclick="setPwrTimer(0)">Cancel</button>
        </div>
      </div>

      <div class="card" style="grid-column:1 / -1;">
        <div class="card-hd">
          <span class="card-title">Couch Media &amp; Active Window</span>
          <span id="fgWinTitle" class="brand-sub">Desktop</span>
        </div>
        <div class="chip-strip" style="margin-top:0;margin-bottom:10px;">
          <button class="kbtn" onclick="mediaRemote('back10')">-10s</button>
          <button class="kbtn" onclick="mediaRemote('playpause')">Play / Pause</button>
          <button class="kbtn" onclick="mediaRemote('fwd10')">+10s</button>
          <button class="kbtn" onclick="mediaRemote('fullscreen')">Fullscreen (F)</button>
          <button class="kbtn" onclick="mediaRemote('mute')">Mute (M)</button>
          <button class="kbtn" onclick="mediaRemote('next')">Next</button>
        </div>
        <div class="chip-strip" style="margin-top:0;">
          <button class="mini-act" onclick="winAct('minimize')">Minimize</button>
          <button class="mini-act" onclick="winAct('maximize')">Max / Restore</button>
          <button class="mini-act" onclick="winAct('switch')">Switch (Alt+Tab)</button>
          <button class="mini-act" style="color:#FF7B73;" onclick="openWinCloseSheet()">Close App</button>
        </div>
      </div>
    </div>
  </section>
  </div>

  <nav class="dock-wrap">
    <div class="dock">
      <button class="dock-btn active" onclick="switchTab('deck',this)">
        <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"><path d="m3 9 9-7 9 7v11a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/><polyline points="9 22 9 12 15 12 15 22"/></svg>
        <span>Deck</span>
      </button>
      <button class="dock-btn" onclick="switchTab('pad',this)">
        <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"><rect x="3" y="4" width="18" height="16" rx="3"/><line x1="3" y1="15" x2="21" y2="15"/><line x1="12" y1="15" x2="12" y2="20"/></svg>
        <span>Trackpad</span>
      </button>
      <button class="dock-btn" onclick="switchTab('clip',this)">
        <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"><rect x="8" y="2" width="8" height="4" rx="1"/><path d="M16 4h2a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2h2"/></svg>
        <span>Sync</span>
      </button>
      <button class="dock-btn" onclick="switchTab('ctrl',this)">
        <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"><line x1="4" y1="21" x2="4" y2="14"/><line x1="4" y1="10" x2="4" y2="3"/><line x1="12" y1="21" x2="12" y2="12"/><line x1="12" y1="8" x2="12" y2="3"/><line x1="20" y1="21" x2="20" y2="16"/><line x1="20" y1="12" x2="20" y2="3"/><line x1="1" y1="14" x2="7" y2="14"/><line x1="9" y1="8" x2="15" y2="8"/><line x1="17" y1="16" x2="23" y2="16"/></svg>
        <span>Controls</span>
      </button>
    </div>
  </nav>
</div>

<script>
const URL_PARAMS = new URLSearchParams(location.search);
const SVG_PLAY = '<svg width="20" height="20" viewBox="0 0 24 24" fill="currentColor"><polygon points="6 4 20 12 6 20 6 4"/></svg>';
const SVG_PAUSE = '<svg width="20" height="20" viewBox="0 0 24 24" fill="currentColor"><rect x="6" y="4" width="4" height="16" rx="1"/><rect x="14" y="4" width="4" height="16" rx="1"/></svg>';
const SVG_VOL = '<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><path d="M15.54 8.46a5 5 0 0 1 0 7.07"/><path d="M19.07 4.93a10 10 0 0 1 0 14.14"/></svg>';
const SVG_MUTE = '<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><line x1="23" y1="9" x2="17" y2="15"/><line x1="17" y1="9" x2="23" y2="15"/></svg>';
const SVG_NOTE = '<svg width="26" height="26" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"><path d="M9 18V5l12-2v13"/><circle cx="6" cy="18" r="3"/><circle cx="18" cy="16" r="3"/></svg>';
const SVG_MIC = '<svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"><path d="M12 2a3 3 0 0 0-3 3v7a3 3 0 0 0 6 0V5a3 3 0 0 0-3-3z"/><path d="M19 10v2a7 7 0 0 1-14 0v-2"/><line x1="12" y1="19" x2="12" y2="22"/></svg>';
const SVG_MIC_OFF = '<svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"><line x1="1" y1="1" x2="23" y2="23"/><path d="M9 9v3a3 3 0 0 0 5.12 2.12M15 9.34V5a3 3 0 0 0-5.94-.6"/><path d="M17 16.95A7 7 0 0 1 5 12v-2m14 0v2a7 7 0 0 1-.11 1.23"/><line x1="12" y1="19" x2="12" y2="22"/></svg>';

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
let autoPaste = localStorage.getItem('meniq_autopaste') !== '0';
const speeds = [1.0, 1.4, 2.0, 2.6];
let speedIdx = parseInt(localStorage.getItem('meniq_speed_idx') || '1', 10) % speeds.length;
let draggingBright = false, draggingVol = false;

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
function updatePrefPills() {
  document.getElementById('invScrollBtn').textContent = 'Invert Scroll: ' + (invertScroll ? 'ON' : 'OFF');
  document.getElementById('invScrollBtn').classList.toggle('active', invertScroll);
  document.getElementById('sensBtn').textContent = 'Speed: ' + speeds[speedIdx] + 'x';
  document.getElementById('autoPastePill').textContent = 'Auto-Paste Ctrl+V: ' + (autoPaste ? 'ON' : 'OFF');
  document.getElementById('autoPastePill').classList.toggle('active', autoPaste);
}
function toggleInvertScroll() { invertScroll = !invertScroll; localStorage.setItem('meniq_inv_scroll', invertScroll ? '1' : '0'); updatePrefPills(); }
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
  const iv = Math.max(0, Math.min(100, Math.round(Number(v) || 0)));
  document.getElementById('volSlider').value = iv;
  document.getElementById('volNum').textContent = iv + '%';
  document.getElementById('ctrlVolSlider').value = iv;
  document.getElementById('ctrlVolNum').textContent = iv + '%';
  document.getElementById('ccVolFill').style.height = iv + '%';
  clearTimeout(window._vt);
  window._vt = setTimeout(() => act('vol', iv), 45);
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

(function initTrackpad() {
  const pad = document.getElementById('padSurface');
  let mode = '';
  let maxTouches = 0;
  let t0Ms = 0, lastTapMs = 0;
  let moved = 0;
  let lastPt = null, lastMid = null, lastDist = 0, s0Mid = null;
  let velX = 0, velY = 0, rafId = 0;
  let moveBufX = 0, moveBufY = 0, moveScheduled = false;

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
    stopInertia();
    const n = e.touches.length;
    maxTouches = Math.max(maxTouches, n);
    if (n === 1 && mode === '') {
      t0Ms = performance.now(); moved = 0;
      lastPt = { x: e.touches[0].clientX, y: e.touches[0].clientY };
      if (t0Ms - lastTapMs < 240) { mode = 'drag1'; sendPad('drag_start'); }
      else mode = 'move1';
    } else if (n === 2) {
      if (mode === 'drag1') sendPad('drag_end');
      mode = 'scroll2'; t0Ms = performance.now(); moved = 0;
      lastMid = mid(e.touches[0], e.touches[1]);
      lastDist = dist(e.touches[0], e.touches[1]);
      velX = 0; velY = 0;
    } else if (n >= 3) {
      mode = 'swipe3'; t0Ms = performance.now(); moved = 0;
      s0Mid = mid(e.touches[0], e.touches[1]);
    }
  }, { passive: false });

  pad.addEventListener('touchmove', e => {
    e.preventDefault();
    const spd = speeds[speedIdx];
    if (e.touches.length === 1 && (mode === 'move1' || mode === 'drag1') && lastPt) {
      const dx = e.touches[0].clientX - lastPt.x;
      const dy = e.touches[0].clientY - lastPt.y;
      lastPt = { x: e.touches[0].clientX, y: e.touches[0].clientY };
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

      if (Math.abs(dd) > 7 && Math.abs(dd) > Math.hypot(dx, dy) * 1.35) {
        sendPad('pinch', 0, Math.round(dd * 4));
      } else {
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
  stEl.style.display = 'block';
  for (let i = 0; i < files.length; ++i) {
    const f = files[i];
    stEl.textContent = `Uploading ${i+1}/${files.length}: ${f.name}...`;
    await api('/api/shelf/upload?name=' + encodeURIComponent(f.name), { method: 'POST', body: f });
  }
  stEl.style.display = 'none';
  toast(`Sent ${files.length} file(s) to Notch Shelf`);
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
async function selectAudioDev(id) {
  await api('/api/audio/select?id=' + encodeURIComponent(id));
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
  document.getElementById('subMeta').textContent = `${data.adapter || 'LAN'} · ${data.ip}:${data.port}`;
  const m = data.media || {};
  document.getElementById('npTitle').textContent = m.hasSession && m.title ? m.title : 'Nothing Playing';
  document.getElementById('npArtist').textContent = m.hasSession && m.artist ? m.artist : 'Start playback on PC';
  document.getElementById('npLyric').textContent = m.lyricLine || '';
  document.getElementById('npApp').textContent = m.app || 'Media';
  document.getElementById('playBtn').innerHTML = m.isPlaying ? SVG_PAUSE : SVG_PLAY;
  const mOut = document.getElementById('muteOutBtn');
  mOut.innerHTML = data.muted ? SVG_MUTE : SVG_VOL;
  mOut.classList.toggle('muted-on', !!data.muted);

  const glow = document.getElementById('npGlow');
  if (m.albumArtB64) {
    document.getElementById('npArt').innerHTML = `<img src="data:image/jpeg;base64,${m.albumArtB64}">`;
    glow.style.backgroundImage = `url("data:image/jpeg;base64,${m.albumArtB64}")`;
    glow.style.opacity = '0.26';
  } else {
    document.getElementById('npArt').innerHTML = SVG_NOTE;
    glow.style.backgroundImage = 'none';
    glow.style.opacity = '0';
  }

  if (!draggingVol) {
    const vol = Math.max(0, Math.min(100, Math.round(data.volume || 0)));
    document.getElementById('volSlider').value = vol;
    document.getElementById('volNum').textContent = vol + '%';
    document.getElementById('ctrlVolSlider').value = vol;
    document.getElementById('ctrlVolNum').textContent = vol + '%';
    document.getElementById('ccVolFill').style.height = vol + '%';
  }

  document.getElementById('micBadge').textContent = data.micMuted ? 'Mic Muted' : 'Mic Live';
  document.getElementById('micBtnLbl').textContent = data.micMuted ? 'Unmute' : 'Mic';
  document.getElementById('micTileIco').innerHTML = data.micMuted ? SVG_MIC_OFF : SVG_MIC;
  document.getElementById('deckMicTile').classList.toggle('warn-on', !!data.micMuted);
  document.getElementById('stCpu').textContent = (data.cpu || 0) + '%';
  document.getElementById('stGpu').textContent = (data.gpu || 0) + '%';
  document.getElementById('stRam').textContent = (data.ram || 0) + '%';

  if (!draggingBright) {
    const bs = document.getElementById('brightSlider');
    const br = Math.max(0, Math.min(100, Math.round(data.brightness ?? 80)));
    bs.value = br;
    bs.disabled = data.brightnessSupported === false;
    document.getElementById('ccBrightPill').classList.toggle('disabled', data.brightnessSupported === false);
    document.getElementById('brightNum').textContent = data.brightnessSupported === false ? '--' : (br + '%');
    document.getElementById('ccBrightFill').style.height = (data.brightnessSupported === false ? 0 : br) + '%';
    document.getElementById('brightNote').textContent = data.brightnessSupported === false ? 'External monitor (WMI brightness unavailable)' : 'Laptop panel WMI brightness';
  }

  const dndBtn = document.getElementById('dndToggleBtn');
  dndBtn.textContent = 'DND: ' + (data.dndOn ? 'ON' : 'OFF');
  dndBtn.classList.toggle('active', !!data.dndOn);
  const cmBtn = document.getElementById('ctrlMuteBtn');
  cmBtn.textContent = data.muted ? 'Speaker Muted' : 'Speaker On';
  cmBtn.classList.toggle('danger-on', !!data.muted);
  const cmicBtn = document.getElementById('ctrlMicBtn');
  cmicBtn.textContent = data.micMuted ? 'Mic Muted' : 'Mic Live';
  cmicBtn.classList.toggle('danger-on', !!data.micMuted);

  const pt = data.powerTimer || {};
  const ptBadge = document.getElementById('pwrTimerBadge');
  ptBadge.textContent = pt.active ? `${pt.mode === 'shutdown' ? 'Shut Down' : 'Sleep'} in ${fmtClockSec(pt.remainingSec)}` : 'Timer Off';
  ptBadge.style.color = pt.active ? '#FFB84D' : '';

  const aw = data.activeWindow || {};
  document.getElementById('fgWinTitle').textContent = aw.title || 'Desktop';

  const devHtml = (data.audioDevices || []).map(d =>
    `<button class="chip ${d.active ? 'active' : ''}" onclick="selectAudioDev('${esc(d.id)}')">${esc(d.name)}</button>`
  ).join('');
  document.getElementById('audioDevChips').innerHTML = devHtml;
  document.getElementById('ctrlAudioDevs').innerHTML = devHtml;

  document.getElementById('appSlots').innerHTML = (data.apps || []).filter(a => a.configured).map(a =>
    `<button class="chip" onclick="act('launch_app','${a.index}')">${esc(a.label || 'App')}</button>`
  ).join('');

  document.getElementById('clipList').innerHTML = (data.clipboard || []).slice(0, 8).map((c, idx) =>
    `<div class="item-row">
      ${c.imageB64 ? `<img class="thumb-sm" src="data:image/jpeg;base64,${c.imageB64}">` : ''}
      <div class="item-main"><div class="item-txt">${esc((c.text || c.preview || 'Image').slice(0,110))}</div><div class="item-sub">${esc(c.source || '')}</div></div>
      <button class="mini-act" onclick="copyPcClip(${idx})">Copy</button>
    </div>`
  ).join('') || `<div class="brand-sub">Clipboard empty</div>`;

  document.getElementById('shelfList').innerHTML = (data.shelf || []).map(s =>
    `<div class="item-row">
      ${s.thumbB64 ? `<img class="thumb-sm" src="data:image/jpeg;base64,${s.thumbB64}">` : ''}
      <div class="item-main"><div class="item-txt">${esc(s.name)}</div><div class="item-sub">${esc(s.size)} &middot; ${esc(s.ext)}</div></div>
      <a class="mini-act" href="/api/shelf/download?idx=${s.index}&${tokQS()}" download="${esc(s.name)}">Save</a>
    </div>`
  ).join('') || `<div class="brand-sub">Drop files from phone or drag onto PC Notch</div>`;

  document.getElementById('mixerList').innerHTML = (data.mixerApps || []).map(a =>
    `<div class="item-row" style="flex-direction:column;align-items:stretch;">
      <div style="display:flex;justify-content:space-between;align-items:center;">
        <span class="item-txt">${esc(a.name)}</span>
        <button class="mini-act" onclick="muteMixer(${a.pid},'${esc(a.proc)}')">${a.muted ? 'Unmute' : 'Mute'}</button>
      </div>
      <div class="slider-row"><input class="sleek-range" type="range" min="0" max="100" value="${a.vol}" oninput="setMixer(${a.pid},'${esc(a.proc)}',this.value)"><span style="width:34px;text-align:right">${a.vol}%</span></div>
    </div>`
  ).join('') || `<div class="brand-sub">No active audio apps</div>`;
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
