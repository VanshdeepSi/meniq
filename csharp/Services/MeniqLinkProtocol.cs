using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OpenPixel.Core;

namespace OpenPixel.Services
{
    /// <summary>
    /// High-throughput HTTP + RFC 6455 WebSocket + chunked file-transfer engine for meniq Link.
    /// Zero HttpListener/URLACL dependencies: binds directly to TcpListener 0.0.0.0:&lt;port&gt;,
    /// streams uploads directly to disk in %USERPROFILE%\Downloads\meniq-drop, and pushes live
    /// clipboard/shelf/media deltas to all connected iPhone Safari/PWA clients over WebSockets.
    /// </summary>
    public static class MeniqLinkProtocol
    {
        private const string WsMagicGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
        private static readonly ConcurrentDictionary<WsClientConn, byte> WsClients = new();
        private static long _lastBroadcastMs;

        private sealed class WsClientConn
        {
            public readonly TcpClient Client;
            public readonly NetworkStream Stream;
            public readonly object WriteLock = new();
            public volatile bool Closed;

            public WsClientConn(TcpClient c, NetworkStream s)
            {
                Client = c;
                Stream = s;
            }
        }

        public static int ActiveWsCount => WsClients.Count;

        public static string GetDropDirectory()
            => ConfigManager.GetPhoneShelfStagingDirectory();

        public static string SaveShelfItemToPhoneDrops(string sourcePath, AppSettings settings = null)
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath)) return "";
            string dropsDir = ConfigManager.GetPhoneDropsDirectory(settings);
            string fileName = Path.GetFileName(sourcePath);
            string destPath = Path.Combine(dropsDir, fileName);
            int counter = 1;
            string stem = Path.GetFileNameWithoutExtension(fileName);
            string ext = Path.GetExtension(fileName);
            while (File.Exists(destPath))
            {
                destPath = Path.Combine(dropsDir, $"{stem}_{counter}{ext}");
                counter++;
            }
            File.Copy(sourcePath, destPath, overwrite: false);
            return destPath;
        }

        public static bool IsTokenValid(GlobalAppState state, Dictionary<string, string> qParams, string bearer, string xToken, string remoteIp)
        {
            string linkTok = LocalNetworkServers.EnsurePhoneLinkToken(state);
            if (qParams.TryGetValue("token", out string qToken) && !string.IsNullOrEmpty(qToken) &&
                FixedTimeEquals(qToken, linkTok))
                return true;
            if (qParams.TryGetValue("tok", out string qTok) && !string.IsNullOrEmpty(qTok))
            {
                if (FixedTimeEquals(qTok, linkTok) || IosDeckWebApp.IsIssuedSessionToken(qTok))
                    return true;
            }
            if (!string.IsNullOrEmpty(bearer) &&
                (FixedTimeEquals(bearer, linkTok) || IosDeckWebApp.IsIssuedSessionToken(bearer)))
                return true;
            if (!string.IsNullOrEmpty(xToken) &&
                (FixedTimeEquals(xToken, linkTok) || IosDeckWebApp.IsIssuedSessionToken(xToken)))
                return true;
            if (qParams.TryGetValue("_cookieTok", out string cookieTok) && !string.IsNullOrEmpty(cookieTok) &&
                (FixedTimeEquals(cookieTok, linkTok) || IosDeckWebApp.IsIssuedSessionToken(cookieTok)))
                return true;
            if (remoteIp == "127.0.0.1" || remoteIp == "::1" || remoteIp == "::ffff:127.0.0.1")
                return true;
            return false;
        }

        private static string ExtractCookieValue(string cookieHeader, string key)
        {
            if (string.IsNullOrEmpty(cookieHeader) || string.IsNullOrEmpty(key)) return "";
            foreach (string part in cookieHeader.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                string k = part.Substring(0, eq).Trim();
                if (k.Equals(key, StringComparison.OrdinalIgnoreCase))
                    return Uri.UnescapeDataString(part.Substring(eq + 1).Trim());
            }
            return "";
        }

        private static bool FixedTimeEquals(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b) || a.Length != b.Length) return false;
            return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
        }

        public static void ServeConnection(GlobalAppState state, TcpClient client)
        {
            NetworkStream ns = client.GetStream();
            if (!TryReadHeaders(ns, out string headerText, out byte[] leftover))
                return;

            string[] lines = headerText.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
            if (lines.Length == 0) return;

            string[] reqParts = lines[0].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string method = reqParts.Length >= 1 ? reqParts[0].ToUpperInvariant() : "GET";
            string target = reqParts.Length >= 2 ? reqParts[1] : "/";

            string path = target;
            string query = "";
            int qIdx = target.IndexOf('?');
            if (qIdx >= 0)
            {
                path = target.Substring(0, qIdx);
                query = target.Substring(qIdx + 1);
            }

            var qParams = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            ParseQueryPairs(query, qParams);

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < lines.Length; ++i)
            {
                int col = lines[i].IndexOf(':');
                if (col <= 0) continue;
                headers[lines[i].Substring(0, col).Trim()] = lines[i].Substring(col + 1).Trim();
            }

            string bearer = "";
            if (headers.TryGetValue("Authorization", out string authVal) && authVal.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                bearer = authVal.Substring(7).Trim();
            headers.TryGetValue("X-Meniq-Token", out string xTok);
            if (headers.TryGetValue("Cookie", out string rawCookie))
            {
                string cTok = ExtractCookieValue(rawCookie, "meniq_tok");
                if (!string.IsNullOrEmpty(cTok)) qParams["_cookieTok"] = cTok;
            }
            string remoteIp = ((IPEndPoint)client.Client.RemoteEndPoint)?.Address.ToString() ?? "";

            if (method == "OPTIONS")
            {
                WriteResponse(ns, "204 No Content", "text/plain", Array.Empty<byte>());
                return;
            }

            // 1. WebSocket Upgrade (/ws or /ios/ws) — accept standalone/null Origins, close with 4001 if unauthorized
            if (headers.TryGetValue("Upgrade", out string upg) &&
                upg.Equals("websocket", StringComparison.OrdinalIgnoreCase) &&
                (path.Equals("/ws", StringComparison.OrdinalIgnoreCase) ||
                 path.Equals("/ios/ws", StringComparison.OrdinalIgnoreCase)))
            {
                if (!headers.TryGetValue("Sec-WebSocket-Key", out string wsKey) || string.IsNullOrWhiteSpace(wsKey))
                    return;

                if (!IsTokenValid(state, qParams, bearer, xTok, remoteIp))
                {
                    RejectWebSocketUnauthorized(ns, wsKey);
                    return;
                }
                RunWebSocketLoop(state, client, ns, wsKey);
                return;
            }

            long contentLength = 0;
            if (headers.TryGetValue("Content-Length", out string clStr))
                long.TryParse(clStr, out contentLength);
            headers.TryGetValue("Content-Type", out string contentType);

            // 2. Streaming Upload (/api/files/upload, /api/shelf/upload, or /ios/api/upload) up to 512 MB
            if (method == "POST" &&
                (path.Equals("/api/files/upload", StringComparison.OrdinalIgnoreCase) ||
                 path.Equals("/api/shelf/upload", StringComparison.OrdinalIgnoreCase) ||
                 path.Equals("/ios/api/upload", StringComparison.OrdinalIgnoreCase)))
            {
                if (!IsTokenValid(state, qParams, bearer, xTok, remoteIp))
                {
                    WriteResponse(ns, "401 Unauthorized", "application/json", Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"Invalid token\"}"));
                    return;
                }
                var (st, ct, body) = HandleStreamingUpload(state, ns, leftover, contentLength, contentType ?? "", qParams, headers);
                WriteResponse(ns, st, ct, body);
                return;
            }

            // 3. Normal HTTP request (<= 16 MB for pasted clipboard photos, <= 2 MB otherwise)
            long maxBody = (path.Equals("/api/clipboard", StringComparison.OrdinalIgnoreCase) ||
                            path.Equals("/ios/api/clipboard", StringComparison.OrdinalIgnoreCase))
                ? 16L * 1024L * 1024L
                : 2L * 1024L * 1024L;
            int bodyCap = (int)Math.Clamp(contentLength, 0, maxBody);
            byte[] bodyBytes = ReadFixedBody(ns, leftover, bodyCap);
            string bodyUtf8 = bodyBytes.Length > 0 ? Encoding.UTF8.GetString(bodyBytes) : "";

            if ((contentType ?? "").Contains("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase) && bodyUtf8.Length > 0)
                ParseQueryPairs(bodyUtf8.Trim(), qParams);

            // Check lightweight meniq Link API routes first
            if (TryHandleLinkApi(state, method, path, qParams, bodyUtf8, bearer, xTok, remoteIp, out var linkResp))
            {
                WriteResponse(ns, linkResp.Status, linkResp.ContentType, linkResp.Body, linkResp.ExtraHeaders);
                return;
            }

            // Reconstruct raw request for existing LocalNetworkServers / IosDeckWebApp handlers
            string fullRaw = headerText + "\r\n\r\n" + bodyUtf8;
            var legacy = LocalNetworkServers.ProcessDeckOrShelfRequest(state, fullRaw, remoteIp);
            WriteResponse(ns, legacy.Status, legacy.ContentType, legacy.Body, legacy.ExtraHeaders);
        }

        private static bool TryHandleLinkApi(
            GlobalAppState state,
            string method,
            string path,
            Dictionary<string, string> qParams,
            string bodyUtf8,
            string bearer,
            string xTok,
            string remoteIp,
            out (string Status, string ContentType, byte[] Body, string ExtraHeaders) resp)
        {
            resp = default;

            if (path.Equals("/icons/apple-touch-icon.png", StringComparison.OrdinalIgnoreCase) ||
                path.Equals("/apple-touch-icon.png", StringComparison.OrdinalIgnoreCase))
            {
                byte[] png = LoadBrandResource("OpenPixel.Brand.apple-touch-icon.png");
                if (png.Length > 0)
                {
                    resp = ("200 OK", "image/png", png, "Cache-Control: public, max-age=86400\r\n");
                    return true;
                }
            }
            if (path.Equals("/icons/icon-192.png", StringComparison.OrdinalIgnoreCase))
            {
                byte[] png = LoadBrandResource("OpenPixel.Brand.icon-192.png");
                if (png.Length > 0)
                {
                    resp = ("200 OK", "image/png", png, "Cache-Control: public, max-age=86400\r\n");
                    return true;
                }
            }
            if (path.Equals("/icons/icon-512.png", StringComparison.OrdinalIgnoreCase))
            {
                byte[] png = LoadBrandResource("OpenPixel.Brand.icon-512.png");
                if (png.Length > 0)
                {
                    resp = ("200 OK", "image/png", png, "Cache-Control: public, max-age=86400\r\n");
                    return true;
                }
            }
            if (path.Equals("/favicon.ico", StringComparison.OrdinalIgnoreCase))
            {
                byte[] ico = LoadBrandResource("OpenPixel.Brand.favicon.ico");
                if (ico.Length > 0)
                {
                    resp = ("200 OK", "image/x-icon", ico, "Cache-Control: public, max-age=86400\r\n");
                    return true;
                }
            }
            if (path.Equals("/manifest.webmanifest", StringComparison.OrdinalIgnoreCase))
            {
                string tokQ = qParams.TryGetValue("token", out string tq1) && !string.IsNullOrEmpty(tq1) ? tq1.Trim()
                            : (qParams.TryGetValue("tok", out string tq2) && !string.IsNullOrEmpty(tq2) ? tq2.Trim()
                            : (qParams.TryGetValue("_cookieTok", out string tqc) && !string.IsNullOrEmpty(tqc) ? tqc.Trim() : ""));
                string startUrl = string.IsNullOrEmpty(tokQ) ? "/ios?pwa=1" : $"/ios?token={Uri.EscapeDataString(tokQ)}&pwa=1";
                string manifest = JsonSerializer.Serialize(new
                {
                    name = "meniq Link",
                    short_name = "meniq",
                    start_url = startUrl,
                    scope = "/",
                    display = "standalone",
                    background_color = "#06070A",
                    theme_color = "#06070A",
                    orientation = "any",
                    icons = new[]
                    {
                        new { src = "/icons/icon-192.png?v=meniq4", sizes = "192x192", type = "image/png", purpose = "any maskable" },
                        new { src = "/icons/icon-512.png?v=meniq4", sizes = "512x512", type = "image/png", purpose = "any maskable" }
                    }
                });
                resp = ("200 OK", "application/manifest+json", Encoding.UTF8.GetBytes(manifest), "Cache-Control: no-store\r\n");
                return true;
            }

            if (path.Equals("/api/ping", StringComparison.OrdinalIgnoreCase))
            {
                string json = JsonSerializer.Serialize(new
                {
                    ok = true,
                    app = "meniq",
                    pcName = Environment.MachineName,
                    wsClients = WsClients.Count,
                    onBattery = PowerAndDisplayProfile.IsBatteryLowPowerActive(state)
                });
                resp = ("200 OK", "application/json", Encoding.UTF8.GetBytes(json), "Cache-Control: no-store\r\n");
                return true;
            }

            bool isClipboard = path.Equals("/api/clipboard", StringComparison.OrdinalIgnoreCase) ||
                               path.Equals("/ios/api/clipboard", StringComparison.OrdinalIgnoreCase);
            bool isShelfDl = path.Equals("/api/shelf/download", StringComparison.OrdinalIgnoreCase) ||
                             path.Equals("/ios/api/download", StringComparison.OrdinalIgnoreCase);
            bool isShelfList = path.Equals("/api/shelf", StringComparison.OrdinalIgnoreCase);
            bool isAudioSel = path.Equals("/api/audio/select", StringComparison.OrdinalIgnoreCase);
            bool isMixerSet = path.Equals("/api/mixer/set", StringComparison.OrdinalIgnoreCase);
            bool isTplApply = path.Equals("/api/template/apply", StringComparison.OrdinalIgnoreCase) ||
                              path.Equals("/api/templates/apply", StringComparison.OrdinalIgnoreCase);
            bool isTplCurrent = path.Equals("/api/templates/current", StringComparison.OrdinalIgnoreCase);
            bool isTplUndo = path.Equals("/api/template/undo", StringComparison.OrdinalIgnoreCase);
            bool isShot = path.Equals("/api/shot", StringComparison.OrdinalIgnoreCase) ||
                          path.Equals("/api/screenshot", StringComparison.OrdinalIgnoreCase);
            bool isDisconnect = path.Equals("/api/disconnect", StringComparison.OrdinalIgnoreCase);
            bool isShelfMutate = path.Equals("/api/shelf/delete", StringComparison.OrdinalIgnoreCase) ||
                                 path.Equals("/api/shelf/clear", StringComparison.OrdinalIgnoreCase);
            bool isPowerAct = path.Equals("/api/power/action", StringComparison.OrdinalIgnoreCase) ||
                              path.Equals("/api/power/display-off", StringComparison.OrdinalIgnoreCase);
            bool isPowerTimer = path.Equals("/api/power/timer", StringComparison.OrdinalIgnoreCase);
            bool isBrightness = path.Equals("/api/system/brightness", StringComparison.OrdinalIgnoreCase);
            bool isDnd = path.Equals("/api/system/dnd", StringComparison.OrdinalIgnoreCase);
            bool isMediaRemote = path.Equals("/api/media/remote", StringComparison.OrdinalIgnoreCase);
            bool isWinAct = path.Equals("/api/window/action", StringComparison.OrdinalIgnoreCase);
            bool isPhoneBat = path.Equals("/api/phone-battery", StringComparison.OrdinalIgnoreCase);
            bool isOpenUrl = path.Equals("/api/open-url", StringComparison.OrdinalIgnoreCase);

            if (!isClipboard && !isShelfDl && !isShelfList && !isAudioSel && !isMixerSet && !isTplApply && !isTplCurrent && !isTplUndo &&
                !isShot && !isDisconnect && !isShelfMutate && !isPowerAct && !isPowerTimer && !isBrightness &&
                !isDnd && !isMediaRemote && !isWinAct && !isPhoneBat && !isOpenUrl)
                return false;

            bool isLoopbackHost = remoteIp == "127.0.0.1" || remoteIp == "::1" || remoteIp == "::ffff:127.0.0.1";
            bool allowLoopbackTemplate = (isTplApply || isTplCurrent || isTplUndo) && isLoopbackHost;
            if (!allowLoopbackTemplate && !IsTokenValid(state, qParams, bearer, xTok, remoteIp))
            {
                resp = ("401 Unauthorized", "application/json", Encoding.UTF8.GetBytes("{\"ok\":false,\"needToken\":true}"), "");
                return true;
            }

            if (state.FirewallBlockedPort != 0) state.FirewallBlockedPort = 0;

            if (isOpenUrl)
            {
                string targetUrl = ExtractJsonString(qParams, bodyUtf8, "url").Trim();
                if (!targetUrl.Contains("://", StringComparison.Ordinal))
                    targetUrl = "https://" + targetUrl;
                if (Uri.TryCreate(targetUrl, UriKind.Absolute, out Uri parsed) &&
                    (parsed.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
                     parsed.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)))
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo(parsed.AbsoluteUri) { UseShellExecute = true });
                        long nowMs = ConfigManager.GetTickMs();
                        lock (state.SyncRoot)
                        {
                            state.ToastPopupType = TopPopupType.Notice;
                            state.ToastTitle = "Opened Link on PC";
                            state.ToastSubtitle = parsed.Host;
                            state.ToastAccent = Color.FromArgb(255, 56, 189, 248);
                            state.ToastIsReminder = false;
                            state.ToastStartMs = nowMs;
                            state.ToastExpireMs = nowMs + 2400;
                            state.ToastActive = true;
                        }
                        WindowsSystemHooks.RequestUiWake();
                        resp = ("200 OK", "application/json", Encoding.UTF8.GetBytes("{\"ok\":true}"), "Cache-Control: no-store\r\n");
                        return true;
                    }
                    catch { }
                }
                resp = ("400 Bad Request", "application/json", Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"Invalid URL\"}"), "Cache-Control: no-store\r\n");
                return true;
            }

            if (isPhoneBat)
            {
                int level = ExtractJsonInt(qParams, bodyUtf8, "level");
                if (level < 0) level = ExtractJsonInt(qParams, bodyUtf8, "battery");
                string chgStr = ExtractJsonString(qParams, bodyUtf8, "charging");
                string dev = ExtractJsonString(qParams, bodyUtf8, "device");
                bool charging = chgStr == "1" || chgStr.Equals("true", StringComparison.OrdinalIgnoreCase);
                if (level >= 0 && level <= 100)
                {
                    lock (state.SyncRoot)
                    {
                        state.PhoneBatteryPercent = level;
                        state.PhoneBatteryCharging = charging;
                        if (!string.IsNullOrWhiteSpace(dev)) state.PhoneDeviceName = dev.Trim();
                        state.PhoneBatteryUpdatedMs = ConfigManager.GetTickMs();
                    }
                    IslandMainForm.InvokeOnUiThread(() => UI.AuxiliaryWindows.ForceRepaintAllWidgets(state));
                    resp = ("200 OK", "application/json", Encoding.UTF8.GetBytes("{\"ok\":true}"), "Cache-Control: no-store\r\n");
                }
                else
                {
                    resp = ("400 Bad Request", "application/json", Encoding.UTF8.GetBytes("{\"ok\":false}"), "Cache-Control: no-store\r\n");
                }
                return true;
            }

            if (isShot)
            {
                byte[] jpg = LocalNetworkServers.CaptureScreenshotJpegBytes();
                if (jpg.Length > 0)
                {
                    resp = ("200 OK", "image/jpeg", jpg, "Cache-Control: no-store\r\nContent-Disposition: inline; filename=\"meniq-screen.jpg\"\r\n");
                    return true;
                }
                resp = ("500 Internal Server Error", "application/json", Encoding.UTF8.GetBytes("{\"ok\":false}"), "");
                return true;
            }

            if (isDisconnect)
            {
                DisconnectAllClients(state);
                resp = ("200 OK", "application/json", Encoding.UTF8.GetBytes("{\"ok\":true}"), "");
                return true;
            }

            if (isAudioSel)
            {
                string devId = ExtractJsonString(qParams, bodyUtf8, "id");
                bool ok = !string.IsNullOrWhiteSpace(devId) && WindowsSystemHooks.SwitchDefaultAudioDevice(state, devId, isCapture: false);
                if (ok) BroadcastSnapshot(state, "audio");
                resp = ("200 OK", "application/json", Encoding.UTF8.GetBytes($"{{\"ok\":{(ok ? "true" : "false")}}}"), "Cache-Control: no-store\r\n");
                return true;
            }

            if (isMixerSet)
            {
                int pid = ExtractJsonInt(qParams, bodyUtf8, "pid");
                string proc = ExtractJsonString(qParams, bodyUtf8, "proc");
                string act = ExtractJsonString(qParams, bodyUtf8, "act");
                if (act == "mute")
                {
                    WindowsSystemHooks.ToggleAppAudioMute(state, pid, proc);
                }
                else if (float.TryParse(ExtractJsonString(qParams, bodyUtf8, "vol"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float vol))
                {
                    WindowsSystemHooks.SetAppAudioVolume(state, pid, proc, Math.Clamp(vol / 100.0f, 0f, 1f));
                }
                BroadcastSnapshot(state, "mixer");
                resp = ("200 OK", "application/json", Encoding.UTF8.GetBytes("{\"ok\":true}"), "Cache-Control: no-store\r\n");
                return true;
            }

            if (isPowerAct)
            {
                string cmd = path.EndsWith("display-off", StringComparison.OrdinalIgnoreCase)
                    ? "display_off"
                    : ExtractJsonString(qParams, bodyUtf8, "cmd");
                if (string.IsNullOrWhiteSpace(cmd)) cmd = "lock";
                LocalNetworkServers.ExecutePowerCommand(state, cmd);
                BroadcastSnapshot(state, "power");
                resp = ("200 OK", "application/json", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { ok = true, cmd })), "Cache-Control: no-store\r\n");
                return true;
            }

            if (isPowerTimer)
            {
                int minutes = ExtractJsonInt(qParams, bodyUtf8, "minutes");
                string mode = ExtractJsonString(qParams, bodyUtf8, "mode");
                if (string.Equals(mode, "cancel", StringComparison.OrdinalIgnoreCase)) minutes = 0;
                LocalNetworkServers.SetPowerTimer(state, minutes, mode);
                string json = JsonSerializer.Serialize(new
                {
                    ok = true,
                    active = state.PowerTimerRemainingSec > 0,
                    mode = state.PowerTimerMode ?? "",
                    remainingSec = state.PowerTimerRemainingSec
                });
                resp = ("200 OK", "application/json", Encoding.UTF8.GetBytes(json), "Cache-Control: no-store\r\n");
                return true;
            }

            if (isBrightness)
            {
                if (qParams.TryGetValue("level", out string lvlStr) || !string.IsNullOrEmpty(ExtractJsonString(qParams, bodyUtf8, "level")))
                {
                    string rawLvl = !string.IsNullOrEmpty(lvlStr) ? lvlStr : ExtractJsonString(qParams, bodyUtf8, "level");
                    if (float.TryParse(rawLvl, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float lvl))
                    {
                        WindowsSystemHooks.SetMonitorBrightnessLevel(state, Math.Clamp(lvl, 0.0f, 100.0f), showPopup: true);
                    }
                }
                bool supported = WindowsSystemHooks.ReadMonitorBrightnessLevel(state, out float curB);
                BroadcastSnapshot(state, "brightness");
                resp = ("200 OK", "application/json", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { ok = true, brightness = (int)MathF.Round(curB), supported })), "Cache-Control: no-store\r\n");
                return true;
            }

            if (isDnd)
            {
                bool nextDnd;
                string onVal = ExtractJsonString(qParams, bodyUtf8, "on");
                lock (state.SyncRoot)
                {
                    if (onVal == "1" || onVal.Equals("true", StringComparison.OrdinalIgnoreCase)) state.DoNotDisturbEnabled = true;
                    else if (onVal == "0" || onVal.Equals("false", StringComparison.OrdinalIgnoreCase)) state.DoNotDisturbEnabled = false;
                    else state.DoNotDisturbEnabled = !state.DoNotDisturbEnabled;
                    nextDnd = state.DoNotDisturbEnabled;
                }
                BroadcastSnapshot(state, "dnd");
                resp = ("200 OK", "application/json", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { ok = true, dndOn = nextDnd })), "Cache-Control: no-store\r\n");
                return true;
            }

            if (isMediaRemote)
            {
                string cmd = ExtractJsonString(qParams, bodyUtf8, "cmd");
                LocalNetworkServers.ExecuteMediaRemoteCommand(state, cmd);
                BroadcastSnapshot(state, "media");
                resp = ("200 OK", "application/json", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { ok = true, cmd })), "Cache-Control: no-store\r\n");
                return true;
            }

            if (isWinAct)
            {
                string cmd = ExtractJsonString(qParams, bodyUtf8, "cmd");
                bool ok = LocalNetworkServers.ExecuteActiveWindowCommand(cmd);
                BroadcastSnapshot(state, "window");
                resp = ("200 OK", "application/json", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { ok, cmd })), "Cache-Control: no-store\r\n");
                return true;
            }

            if (isTplUndo)
            {
                bool undone = false;
                IslandMainForm.InvokeOnUiThread(() => undone = DesktopTemplateService.UndoLastTemplate(state));
                if (undone) BroadcastSnapshot(state, "template");
                resp = ("200 OK", "application/json", Encoding.UTF8.GetBytes($"{{\"ok\":{(undone ? "true" : "false")}}}"), "Cache-Control: no-store\r\n");
                return true;
            }

            if (isTplCurrent)
            {
                DesktopTemplateSpec curSpec = null;
                IslandMainForm.InvokeOnUiThread(() => curSpec = DesktopTemplateService.CaptureCurrentAsTemplate(state, "My meniq Setup", "Imported live from PC"));
                curSpec ??= DesktopTemplateService.CaptureCurrentAsTemplate(state, "My meniq Setup", "Imported live from PC");
                string curJson = JsonSerializer.Serialize(new
                {
                    ok = true,
                    pcName = Environment.MachineName,
                    spec = curSpec,
                    activeWallpaper = state.Settings.ActiveBuiltInWallpaper ?? ""
                });
                resp = ("200 OK", "application/json", Encoding.UTF8.GetBytes(curJson), "Cache-Control: no-store\r\n");
                return true;
            }

            if (isTplApply)
            {
                string tplId = ExtractJsonString(qParams, bodyUtf8, "id");
                bool ok = DesktopTemplateService.ApplyTemplateFromHubPayloadAwaitableAsync(state, tplId, bodyUtf8).GetAwaiter().GetResult();
                string resJson = JsonSerializer.Serialize(new
                {
                    ok,
                    id = state.Settings.ActiveDesktopTemplateId,
                    applied = ok
                });
                resp = (ok ? "200 OK" : "500 Internal Server Error", "application/json", Encoding.UTF8.GetBytes(resJson), "Cache-Control: no-store\r\n");
                return true;
            }

            if (isClipboard)
            {
                if (method == "POST")
                {
                    string imgDataUrl = ExtractJsonString(qParams, bodyUtf8, "imageDataUrl");
                    bool autoPaste = ExtractJsonBool(qParams, bodyUtf8, "autoPaste");
                    if (!string.IsNullOrEmpty(imgDataUrl))
                    {
                        bool imgCopied = ApplyPhoneClipboardImageToPc(state, imgDataUrl, autoPaste);
                        string imgJson = JsonSerializer.Serialize(new { ok = imgCopied, copied = imgCopied, autoPaste });
                        resp = (imgCopied ? "200 OK" : "400 Bad Request", "application/json", Encoding.UTF8.GetBytes(imgJson), "Cache-Control: no-store\r\n");
                        return true;
                    }
                    string incomingText = ExtractClipboardPostText(qParams, bodyUtf8);
                    if (string.IsNullOrEmpty(incomingText))
                    {
                        resp = ("400 Bad Request", "application/json", Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"Empty clipboard text\"}"), "");
                        return true;
                    }
                    bool copied = ApplyPhoneClipboardToPc(state, incomingText, autoPaste);
                    string json = JsonSerializer.Serialize(new { ok = true, copied, autoPaste, length = incomingText.Length });
                    resp = ("200 OK", "application/json", Encoding.UTF8.GetBytes(json), "Cache-Control: no-store\r\n");
                    return true;
                }
                else
                {
                    string json = BuildClipboardHistoryJson(state);
                    resp = ("200 OK", "application/json", Encoding.UTF8.GetBytes(json), "Cache-Control: no-store\r\n");
                    return true;
                }
            }

            if (isShelfList)
            {
                string json = JsonSerializer.Serialize(new { ok = true, shelf = BuildShelfListObjects(state) });
                resp = ("200 OK", "application/json", Encoding.UTF8.GetBytes(json), "Cache-Control: no-store\r\n");
                return true;
            }

            if (isShelfDl)
            {
                if (!qParams.TryGetValue("idx", out string sIdx) || !int.TryParse(sIdx, out int idx))
                {
                    resp = ("400 Bad Request", "application/json", Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"Bad idx\"}"), "");
                    return true;
                }
                string fullPath = "";
                string fileName = "file";
                lock (state.SyncRoot)
                {
                    if (idx >= 0 && idx < state.ShelfFiles.Count)
                    {
                        fullPath = state.ShelfFiles[idx].FullPath ?? "";
                        fileName = state.ShelfFiles[idx].DisplayName ?? Path.GetFileName(fullPath);
                    }
                }
                if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath))
                {
                    resp = ("404 Not Found", "application/json", Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"File not found\"}"), "");
                    return true;
                }
                var fi = new FileInfo(fullPath);
                if (fi.Length > 512L * 1024L * 1024L)
                {
                    resp = ("413 Payload Too Large", "application/json", Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"File exceeds 512MB\"}"), "");
                    return true;
                }
                string mime = GetMimeTypeForExtension(Path.GetExtension(fileName));
                string safeAscii = LocalNetworkServers.SanitizeAsciiFilename(fileName);
                string utf8Name = Uri.EscapeDataString(string.IsNullOrEmpty(fileName) ? safeAscii : fileName);
                string disp = $"Content-Disposition: attachment; filename=\"{safeAscii}\"; filename*=UTF-8''{utf8Name}\r\n";
                resp = ("200 OK", mime, File.ReadAllBytes(fullPath), disp);
                return true;
            }

            if (path.Equals("/api/shelf/delete", StringComparison.OrdinalIgnoreCase) ||
                path.Equals("/api/shelf/clear", StringComparison.OrdinalIgnoreCase))
            {
                if (path.EndsWith("clear", StringComparison.OrdinalIgnoreCase))
                {
                    int n = WindowsSystemHooks.ClearShelfFiles(state);
                    resp = ("200 OK", "application/json", Encoding.UTF8.GetBytes($"{{\"ok\":true,\"cleared\":{n}}}"), "");
                    return true;
                }
                if (qParams.TryGetValue("idx", out string sDelIdx) && int.TryParse(sDelIdx, out int delIdx))
                {
                    WindowsSystemHooks.RemoveShelfFileAt(state, delIdx);
                    resp = ("200 OK", "application/json", Encoding.UTF8.GetBytes("{\"ok\":true}"), "");
                    return true;
                }
                resp = ("400 Bad Request", "application/json", Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"Bad idx\"}"), "");
                return true;
            }

            return false;
        }

        private static string ExtractClipboardPostText(Dictionary<string, string> qParams, string bodyUtf8)
        {
            if (qParams.TryGetValue("text", out string qt) && !string.IsNullOrWhiteSpace(qt))
                return qt;
            if (!string.IsNullOrWhiteSpace(bodyUtf8))
            {
                string trimmed = bodyUtf8.Trim();
                if (trimmed.StartsWith("{"))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(trimmed);
                        if (doc.RootElement.TryGetProperty("text", out var tProp) && tProp.ValueKind == JsonValueKind.String)
                            return tProp.GetString() ?? "";
                    }
                    catch { }
                }
                return trimmed;
            }
            return "";
        }

        private static byte[] LoadBrandResource(string resourceName)
        {
            try
            {
                using var s = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
                if (s == null) return Array.Empty<byte>();
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                return ms.ToArray();
            }
            catch { return Array.Empty<byte>(); }
        }

        private static string ExtractJsonString(Dictionary<string, string> qParams, string bodyUtf8, string key)
        {
            if (qParams != null && qParams.TryGetValue(key, out string qv) && !string.IsNullOrEmpty(qv))
                return qv;
            if (!string.IsNullOrWhiteSpace(bodyUtf8) && bodyUtf8.TrimStart().StartsWith("{"))
            {
                try
                {
                    using var doc = JsonDocument.Parse(bodyUtf8);
                    if (doc.RootElement.TryGetProperty(key, out var p))
                    {
                        if (p.ValueKind == JsonValueKind.String) return p.GetString() ?? "";
                        if (p.ValueKind == JsonValueKind.Number) return p.ToString();
                    }
                }
                catch { }
            }
            return "";
        }

        private static int ExtractJsonInt(Dictionary<string, string> qParams, string bodyUtf8, string key)
            => int.TryParse(ExtractJsonString(qParams, bodyUtf8, key), out int v) ? v : 0;

        private static bool ExtractJsonBool(Dictionary<string, string> qParams, string bodyUtf8, string key)
        {
            if (qParams != null && qParams.TryGetValue(key, out string qv))
                return qv == "1" || qv.Equals("true", StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(bodyUtf8) && bodyUtf8.TrimStart().StartsWith("{"))
            {
                try
                {
                    using var doc = JsonDocument.Parse(bodyUtf8);
                    if (doc.RootElement.TryGetProperty(key, out var p) &&
                        (p.ValueKind == JsonValueKind.True || p.ValueKind == JsonValueKind.False))
                        return p.GetBoolean();
                }
                catch { }
            }
            return false;
        }

        private static bool ApplyPhoneClipboardToPc(GlobalAppState state, string text, bool autoPaste = false)
        {
            bool copied = false;
            try
            {
                WindowsSystemHooks.SuppressNextClipboardUpdate(1600);
                var th = new Thread(() =>
                {
                    try { System.Windows.Forms.Clipboard.SetText(text); copied = true; } catch { }
                });
                th.SetApartmentState(ApartmentState.STA);
                th.Start();
                th.Join(500);
            }
            catch { }

            if (copied && autoPaste)
            {
                Thread.Sleep(35);
                LocalNetworkServers.SendCtrlV();
            }

            long nowMs = ConfigManager.GetTickMs();
            WindowsSystemHooks.RecordPhoneClipboardText(state, text, nowMs);
            lock (state.SyncRoot)
            {
                state.ToastPopupType = TopPopupType.Notice;
                state.ToastTitle = autoPaste ? "Pasted into App" : "Copied from iPhone";
                state.ToastSubtitle = text.Length > 48 ? text.Substring(0, 48).Replace("\r", "").Replace("\n", " ") + "…" : text.Replace("\r", "").Replace("\n", " ");
                state.ToastAccent = Color.FromArgb(255, 48, 209, 88);
                state.ToastIsReminder = false;
                state.ToastStartMs = nowMs;
                state.ToastExpireMs = nowMs + 2800;
                state.ToastActive = true;
            }
            WindowsSystemHooks.RequestUiWake();
            BroadcastSnapshot(state, "clipboard");
            return copied;
        }

        private static bool ApplyPhoneClipboardImageToPc(GlobalAppState state, string dataUrl, bool autoPaste = false)
        {
            try
            {
                int comma = dataUrl.IndexOf(',');
                string b64 = comma >= 0 ? dataUrl.Substring(comma + 1) : dataUrl;
                byte[] bytes = Convert.FromBase64String(b64);
                bool copied = false;
                WindowsSystemHooks.SuppressNextClipboardUpdate(1600);
                var th = new Thread(() =>
                {
                    try
                    {
                        using var ms = new MemoryStream(bytes);
                        using var img = System.Drawing.Image.FromStream(ms);
                        using var bmp = new System.Drawing.Bitmap(img);
                        System.Windows.Forms.Clipboard.SetImage(bmp);
                        copied = true;
                    }
                    catch
                    {
                        try
                        {
                            using var skBmp = SkiaSharp.SKBitmap.Decode(bytes);
                            if (skBmp != null && skBmp.Width > 0 && skBmp.Height > 0)
                            {
                                using var gdiBmp = new System.Drawing.Bitmap(skBmp.Width, skBmp.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                                var bd = gdiBmp.LockBits(new Rectangle(0, 0, skBmp.Width, skBmp.Height), System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                                try
                                {
                                    int rawBytes = skBmp.RowBytes * skBmp.Height;
                                    byte[] raw = new byte[rawBytes];
                                    System.Runtime.InteropServices.Marshal.Copy(skBmp.GetPixels(), raw, 0, rawBytes);
                                    System.Runtime.InteropServices.Marshal.Copy(raw, 0, bd.Scan0, Math.Min(rawBytes, bd.Stride * skBmp.Height));
                                }
                                finally { gdiBmp.UnlockBits(bd); }
                                System.Windows.Forms.Clipboard.SetImage(gdiBmp);
                                copied = true;
                            }
                        }
                        catch { }
                    }
                });
                th.SetApartmentState(ApartmentState.STA);
                th.Start();
                th.Join(900);
                if (copied && autoPaste)
                {
                    Thread.Sleep(45);
                    LocalNetworkServers.SendCtrlV();
                }
                if (copied)
                {
                    long nowMs = ConfigManager.GetTickMs();
                    lock (state.SyncRoot)
                    {
                        state.ToastPopupType = TopPopupType.Notice;
                        state.ToastTitle = autoPaste ? "Pasted Image into App" : "Image from iPhone";
                        state.ToastSubtitle = "Ready on Windows clipboard";
                        state.ToastAccent = Color.FromArgb(255, 48, 209, 88);
                        state.ToastIsReminder = false;
                        state.ToastStartMs = nowMs;
                        state.ToastExpireMs = nowMs + 1600;
                        state.ToastActive = true;
                    }
                    WindowsSystemHooks.RequestUiWake();
                    BroadcastSnapshot(state, "clipboard");
                }
                return copied;
            }
            catch { return false; }
        }

        private static string BuildClipboardHistoryJson(GlobalAppState state)
        {
            var items = BuildClipboardObjects(state);
            return JsonSerializer.Serialize(new
            {
                ok = true,
                latest = items.Count > 0 ? items[0] : null,
                history = items
            });
        }

        internal static List<object> BuildClipboardObjects(GlobalAppState state)
        {
            var snap = new List<(ClipboardCategory Cat, string Text, string Preview, string Source, bool Pinned, string ImagePath)>();
            lock (state.SyncRoot)
            {
                for (int i = 0; i < Math.Min(15, state.ClipboardHistory.Count); ++i)
                {
                    var ci = state.ClipboardHistory[i];
                    if (ci == null) continue;
                    string txt = ci.Text ?? "";
                    if (txt.Length > 1000) txt = txt.Substring(0, 1000);
                    snap.Add((ci.Category, txt, ci.Preview ?? "", ci.SourceInfo ?? "Clipboard", ci.IsPinned, ci.ImagePath ?? ""));
                }
            }
            var list = new List<object>(snap.Count);
            for (int i = 0; i < snap.Count; ++i)
            {
                var it = snap[i];
                string imgB64 = (it.Cat == ClipboardCategory.Images && !string.IsNullOrEmpty(it.ImagePath))
                    ? ShelfThumbCacheService.GetCachedBase64OrEnqueue(state, it.ImagePath)
                    : "";
                list.Add(new
                {
                    index = i,
                    category = it.Cat.ToString(),
                    text = it.Text,
                    preview = it.Preview,
                    source = it.Source,
                    pinned = it.Pinned,
                    imageB64 = imgB64
                });
            }
            return list;
        }

        internal static List<object> BuildShelfListObjects(GlobalAppState state)
        {
            var snap = new List<(string FullPath, string DisplayName, string Ext, long FileSize, bool IsImage)>();
            lock (state.SyncRoot)
            {
                for (int i = 0; i < Math.Min(12, state.ShelfFiles.Count); ++i)
                {
                    var sf = state.ShelfFiles[i];
                    if (sf == null) continue;
                    snap.Add((sf.FullPath ?? "", sf.DisplayName ?? "", (sf.Extension ?? "").TrimStart('.').ToUpperInvariant(), sf.FileSize, sf.IsImage));
                }
            }
            var shelf = new List<object>(snap.Count);
            for (int i = 0; i < snap.Count; ++i)
            {
                var sf = snap[i];
                bool isImg = sf.IsImage || sf.Ext is "PNG" or "JPG" or "JPEG" or "BMP" or "GIF" or "WEBP" or "HEIC" or "HEIF";
                shelf.Add(new
                {
                    index = i,
                    name = sf.DisplayName,
                    ext = sf.Ext,
                    sizeBytes = sf.FileSize,
                    size = MemoryOptimizerService.FormatBytes(sf.FileSize),
                    isImage = isImg,
                    thumbB64 = isImg ? ShelfThumbCacheService.GetCachedBase64OrEnqueue(state, sf.FullPath) : ""
                });
            }
            return shelf;
        }

        private static (string Status, string ContentType, byte[] Body) HandleStreamingUpload(
            GlobalAppState state,
            NetworkStream ns,
            byte[] leftover,
            long contentLength,
            string contentType,
            Dictionary<string, string> qParams,
            Dictionary<string, string> headers)
        {
            const long MaxUploadBytes = 512L * 1024L * 1024L;
            if (contentLength <= 0 || contentLength > MaxUploadBytes)
                return ("400 Bad Request", "application/json", Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"Invalid upload size (1B..512MB)\"}"));

            string desiredName = "";
            if (qParams.TryGetValue("name", out string qName)) desiredName = qName;
            else if (headers.TryGetValue("X-File-Name", out string xName)) desiredName = Uri.UnescapeDataString(xName);

            string dropDir = GetDropDirectory();
            string boundary = ExtractMultipartBoundary(contentType);

            try
            {
                string savedPath;
                string displayName;
                long savedBytes;

                if (!string.IsNullOrEmpty(boundary))
                {
                    (savedPath, displayName, savedBytes) = StreamMultipartFileToDisk(ns, leftover, contentLength, boundary, dropDir, desiredName);
                }
                else
                {
                    displayName = MakeSafeFilename(string.IsNullOrWhiteSpace(desiredName) ? $"iphone_{DateTime.Now:yyyyMMdd_HHmmss}.bin" : desiredName);
                    savedPath = MakeUniquePath(dropDir, displayName);
                    string tempUploading = Path.Combine(dropDir, $".upload_{Guid.NewGuid():N}.uploading");
                    try
                    {
                        savedBytes = StreamRawToDisk(ns, leftover, contentLength, tempUploading);
                        if (savedBytes > 0 && File.Exists(tempUploading))
                        {
                            File.Move(tempUploading, savedPath, overwrite: true);
                        }
                    }
                    finally
                    {
                        try { if (File.Exists(tempUploading)) File.Delete(tempUploading); } catch { }
                    }
                }

                if (string.IsNullOrEmpty(savedPath) || !File.Exists(savedPath) || savedBytes <= 0)
                    return ("400 Bad Request", "application/json", Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"No file payload found\"}"));

                string ext = Path.GetExtension(savedPath).ToLowerInvariant();
                bool isImg = ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".heic" or ".heif";
                var item = new ShelfFileItem
                {
                    FullPath = savedPath,
                    DisplayName = Path.GetFileName(savedPath),
                    Extension = ext,
                    FileSize = savedBytes,
                    IsImage = isImg,
                    Origin = ShelfItemOrigin.PhoneUpload
                };

                List<ShelfFileItem> trimmed = null;
                lock (state.SyncRoot)
                {
                    state.ShelfFiles.Insert(0, item);
                    while (state.ShelfFiles.Count > 12)
                    {
                        var last = state.ShelfFiles[state.ShelfFiles.Count - 1];
                        state.ShelfFiles.RemoveAt(state.ShelfFiles.Count - 1);
                        trimmed ??= new List<ShelfFileItem>();
                        trimmed.Add(last);
                    }

                    long nowMs = ConfigManager.GetTickMs();
                    state.ToastPopupType = TopPopupType.Notice;
                    state.ToastTitle = "Received from iPhone";
                    state.ToastSubtitle = $"{item.DisplayName} ({MemoryOptimizerService.FormatBytes(savedBytes)})";
                    state.ToastAccent = Color.FromArgb(255, 43, 228, 234);
                    state.ToastAppName = "meniq Link";
                    state.ToastIsReminder = false;
                    state.ToastStartMs = nowMs;
                    state.ToastExpireMs = nowMs + 4200;
                    state.ToastActive = true;
                }

                if (trimmed != null)
                {
                    foreach (var old in trimmed)
                    {
                        OpenPixel.UI.IslandTabsRenderer.ReleaseShelfThumb(old.FullPath);
                        LocalNetworkServers.InvalidateShelfThumb(old.FullPath);
                        WindowsSystemHooks.TryDeleteOwnedPhoneUploadFile(old, state.Settings);
                    }
                }

                ConfigManager.FlushPersistentCollectionsIfChanged(state);
                if (isImg) ShelfThumbCacheService.EnqueueDecode(state, savedPath);
                WindowsSystemHooks.RequestUiWake();
                BroadcastSnapshot(state, "shelf");

                string okJson = JsonSerializer.Serialize(new
                {
                    ok = true,
                    name = item.DisplayName,
                    sizeBytes = savedBytes,
                    path = savedPath,
                    index = 0
                });
                return ("200 OK", "application/json", Encoding.UTF8.GetBytes(okJson));
            }
            catch (Exception ex)
            {
                ConfigManager.LogCrash("MeniqLinkUpload", ex);
                return ("500 Internal Server Error", "application/json", Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"Upload failed\"}"));
            }
        }

        private static long StreamRawToDisk(NetworkStream ns, byte[] leftover, long contentLength, string outPath)
        {
            long remaining = contentLength;
            using var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536);
            if (leftover != null && leftover.Length > 0)
            {
                int take = (int)Math.Min(leftover.Length, remaining);
                fs.Write(leftover, 0, take);
                remaining -= take;
            }
            byte[] buf = new byte[65536];
            while (remaining > 0)
            {
                int toRead = (int)Math.Min(buf.Length, remaining);
                int n = ns.Read(buf, 0, toRead);
                if (n <= 0) break;
                fs.Write(buf, 0, n);
                remaining -= n;
            }
            return contentLength - remaining;
        }

        private static (string Path, string FileName, long Bytes) StreamMultipartFileToDisk(
            NetworkStream ns, byte[] leftover, long contentLength, string boundary, string dropDir, string fallbackName)
        {
            string tempSpool = Path.Combine(dropDir, $".spool_{Guid.NewGuid():N}.uploading");
            string tempPart = Path.Combine(dropDir, $".part_{Guid.NewGuid():N}.uploading");
            try
            {
                long total = StreamRawToDisk(ns, leftover, contentLength, tempSpool);
                byte[] crlfCrlf = new byte[] { 13, 10, 13, 10 };

                string safeName;
                string finalPath;
                long copyLen;
                using (var fs = new FileStream(tempSpool, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    int probeLen = (int)Math.Min(8192, total);
                    byte[] headProbe = new byte[probeLen];
                    fs.ReadExactly(headProbe, 0, probeLen);

                    int hdrEnd = IndexOfBytes(headProbe, crlfCrlf, 0, probeLen);
                    if (hdrEnd < 0) return ("", "", 0);
                    string partHeader = Encoding.UTF8.GetString(headProbe, 0, hdrEnd);
                    string parsedName = ExtractMultipartFilename(partHeader);
                    if (string.IsNullOrWhiteSpace(parsedName)) parsedName = fallbackName;
                    if (string.IsNullOrWhiteSpace(parsedName)) parsedName = $"iphone_{DateTime.Now:yyyyMMdd_HHmmss}.bin";
                    safeName = MakeSafeFilename(parsedName);
                    finalPath = MakeUniquePath(dropDir, safeName);

                    long dataStart = hdrEnd + 4;
                    int tailCheckLen = (int)Math.Min(512, total - dataStart);
                    long tailStart = Math.Max(dataStart, total - tailCheckLen);
                    byte[] tailBuf = new byte[tailCheckLen];
                    fs.Position = tailStart;
                    fs.ReadExactly(tailBuf, 0, tailCheckLen);

                    byte[] endMarker = Encoding.ASCII.GetBytes("\r\n--" + boundary);
                    int markerRel = IndexOfBytes(tailBuf, endMarker, 0, tailCheckLen);
                    long dataEnd = markerRel >= 0 ? tailStart + markerRel : total;
                    copyLen = Math.Max(0, dataEnd - dataStart);

                    fs.Position = dataStart;
                    using (var outFs = new FileStream(tempPart, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
                    {
                        byte[] buf = new byte[65536];
                        long rem = copyLen;
                        while (rem > 0)
                        {
                            int n = fs.Read(buf, 0, (int)Math.Min(buf.Length, rem));
                            if (n <= 0) break;
                            outFs.Write(buf, 0, n);
                            rem -= n;
                        }
                        outFs.Flush();
                    }
                }

                // Atomic swap only after FileStreams are closed/flushed
                File.Move(tempPart, finalPath, overwrite: true);
                return (finalPath, Path.GetFileName(finalPath), copyLen);
            }
            finally
            {
                try { if (File.Exists(tempSpool)) File.Delete(tempSpool); } catch { }
                try { if (File.Exists(tempPart)) File.Delete(tempPart); } catch { }
            }
        }

        private static string ExtractMultipartBoundary(string contentType)
        {
            if (string.IsNullOrEmpty(contentType)) return "";
            int idx = contentType.IndexOf("boundary=", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return "";
            string b = contentType.Substring(idx + 9).Trim();
            int semi = b.IndexOf(';');
            if (semi >= 0) b = b.Substring(0, semi).Trim();
            return b.Trim('"');
        }

        private static string ExtractMultipartFilename(string partHeaders)
        {
            int idx = partHeaders.IndexOf("filename=\"", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                idx += 10;
                int end = partHeaders.IndexOf('"', idx);
                if (end > idx) return Path.GetFileName(partHeaders.Substring(idx, end - idx));
            }
            return "";
        }

        private static int IndexOfBytes(byte[] haystack, byte[] needle, int start, int count)
        {
            int limit = Math.Min(haystack.Length, start + count) - needle.Length;
            for (int i = start; i <= limit; ++i)
            {
                bool match = true;
                for (int j = 0; j < needle.Length; ++j)
                {
                    if (haystack[i + j] != needle[j]) { match = false; break; }
                }
                if (match) return i;
            }
            return -1;
        }

        private static string MakeSafeFilename(string raw)
        {
            string baseName = Path.GetFileName(raw ?? "").Trim();
            if (string.IsNullOrEmpty(baseName)) baseName = "file";
            foreach (char bad in Path.GetInvalidFileNameChars())
                baseName = baseName.Replace(bad, '_');
            return baseName;
        }

        private static string MakeUniquePath(string dir, string fileName)
        {
            string path = Path.Combine(dir, fileName);
            if (!File.Exists(path)) return path;
            string stem = Path.GetFileNameWithoutExtension(fileName);
            string ext = Path.GetExtension(fileName);
            for (int n = 1; n < 1000; ++n)
            {
                string cand = Path.Combine(dir, $"{stem} ({n}){ext}");
                if (!File.Exists(cand)) return cand;
            }
            return Path.Combine(dir, $"{stem}_{DateTime.Now.Ticks}{ext}");
        }

        private static string GetMimeTypeForExtension(string ext) => (ext ?? "").ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".heic" => "image/heic",
            ".svg" => "image/svg+xml",
            ".mp4" => "video/mp4",
            ".mov" => "video/quicktime",
            ".pdf" => "application/pdf",
            ".txt" => "text/plain; charset=utf-8",
            ".json" => "application/json",
            ".zip" => "application/zip",
            _ => "application/octet-stream"
        };

        private static void RejectWebSocketUnauthorized(NetworkStream ns, string clientKey)
        {
            try
            {
                string accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(clientKey.Trim() + WsMagicGuid)));
                string handshake =
                    "HTTP/1.1 101 Switching Protocols\r\n" +
                    "Upgrade: websocket\r\n" +
                    "Connection: Upgrade\r\n" +
                    $"Sec-WebSocket-Accept: {accept}\r\n\r\n";
                byte[] hs = Encoding.ASCII.GetBytes(handshake);
                ns.Write(hs, 0, hs.Length);
                byte[] reason = Encoding.UTF8.GetBytes("Unauthorized");
                byte[] closePayload = new byte[2 + reason.Length];
                closePayload[0] = (byte)(4001 >> 8);
                closePayload[1] = (byte)(4001 & 0xFF);
                Buffer.BlockCopy(reason, 0, closePayload, 2, reason.Length);
                byte[] frame = new byte[2 + closePayload.Length];
                frame[0] = 0x88; // FIN + Close
                frame[1] = (byte)closePayload.Length;
                Buffer.BlockCopy(closePayload, 0, frame, 2, closePayload.Length);
                ns.Write(frame, 0, frame.Length);
                ns.Flush();
            }
            catch { }
        }

        private static void RunWebSocketLoop(GlobalAppState state, TcpClient client, NetworkStream ns, string clientKey)
        {
            string accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(clientKey.Trim() + WsMagicGuid)));
            string handshake =
                "HTTP/1.1 101 Switching Protocols\r\n" +
                "Upgrade: websocket\r\n" +
                "Connection: Upgrade\r\n" +
                $"Sec-WebSocket-Accept: {accept}\r\n\r\n";
            byte[] hsBytes = Encoding.ASCII.GetBytes(handshake);
            ns.Write(hsBytes, 0, hsBytes.Length);
            ns.Flush();

            client.ReceiveTimeout = 90000;
            client.SendTimeout = 10000;
            var conn = new WsClientConn(client, ns);
            WsClients.TryAdd(conn, 0);
            state.ConnectedWsClients = WsClients.Count;
            if (state.FirewallBlockedPort != 0) state.FirewallBlockedPort = 0;
            WindowsSystemHooks.RequestUiWake();

            try
            {
                // Push initial sync payload immediately
                string initPayload = JsonSerializer.Serialize(new
                {
                    type = "sync",
                    state = JsonDocument.Parse(IosDeckWebApp.BuildStateJson(state)).RootElement,
                    clipboardHistory = BuildClipboardObjects(state)
                });
                SendWsTextFrame(conn, initPayload);

                // Read frames until client closes
                while (!conn.Closed && client.Connected)
                {
                    int b0 = ns.ReadByte();
                    if (b0 < 0) break;
                    int b1 = ns.ReadByte();
                    if (b1 < 0) break;

                    int opcode = b0 & 0x0F;
                    bool masked = (b1 & 0x80) != 0;
                    long len = b1 & 0x7F;
                    if (len == 126)
                    {
                        byte[] ex = ReadExact(ns, 2);
                        if (ex == null) break;
                        len = (ex[0] << 8) | ex[1];
                    }
                    else if (len == 127)
                    {
                        byte[] ex = ReadExact(ns, 8);
                        if (ex == null) break;
                        len = 0;
                        for (int i = 0; i < 8; ++i) len = (len << 8) | ex[i];
                    }
                    if (len > 1024 * 1024) break;

                    byte[] maskKey = masked ? ReadExact(ns, 4) : null;
                    if (masked && maskKey == null) break;

                    byte[] payload = len > 0 ? ReadExact(ns, (int)len) : Array.Empty<byte>();
                    if (payload == null) break;
                    if (masked && maskKey != null)
                    {
                        for (int i = 0; i < payload.Length; ++i)
                            payload[i] ^= maskKey[i % 4];
                    }

                    if (opcode == 0x8) // Close
                    {
                        SendWsControlFrame(conn, 0x8, Array.Empty<byte>());
                        break;
                    }
                    if (opcode == 0x9) // Ping -> Pong
                    {
                        SendWsControlFrame(conn, 0xA, payload);
                        continue;
                    }
                    if (opcode == 0x1 && payload.Length > 0) // Text
                    {
                        HandleWsClientMessage(state, conn, Encoding.UTF8.GetString(payload));
                    }
                }
            }
            catch { }
            finally
            {
                conn.Closed = true;
                WsClients.TryRemove(conn, out _);
                state.ConnectedWsClients = WsClients.Count;
                WindowsSystemHooks.RequestUiWake();
            }
        }

        public static void DisconnectAllClients(GlobalAppState state)
        {
            foreach (var conn in WsClients.Keys)
            {
                conn.Closed = true;
                try { conn.Client.Close(); } catch { }
            }
            WsClients.Clear();
            if (state != null) state.ConnectedWsClients = 0;
            WindowsSystemHooks.RequestUiWake();
        }

        private static void HandleWsClientMessage(GlobalAppState state, WsClientConn conn, string msg)
        {
            try
            {
                if (state.FirewallBlockedPort != 0) state.FirewallBlockedPort = 0;
                using var doc = JsonDocument.Parse(msg);
                string type = doc.RootElement.TryGetProperty("type", out var tp) ? (tp.GetString() ?? "") : "";
                if (type == "ping")
                {
                    long ts = doc.RootElement.TryGetProperty("ts", out var tEl) && tEl.TryGetInt64(out long tVal) ? tVal : 0;
                    SendWsTextFrame(conn, $"{{\"type\":\"pong\",\"ts\":{ts}}}");
                }
                else if (type == "pad")
                {
                    string act = doc.RootElement.TryGetProperty("a", out var ap) ? (ap.GetString() ?? "") : "";
                    int dx = doc.RootElement.TryGetProperty("dx", out var dxEl) && dxEl.TryGetInt32(out int xVal) ? xVal : 0;
                    int dy = doc.RootElement.TryGetProperty("dy", out var dyEl) && dyEl.TryGetInt32(out int yVal) ? yVal : 0;
                    string txt = doc.RootElement.TryGetProperty("text", out var txEl) ? (txEl.GetString() ?? "") : "";
                    LocalNetworkServers.ExecutePadCommand(act, dx, dy, txt);
                }
                else if (type == "clipboard" && doc.RootElement.TryGetProperty("text", out var clipTxt))
                {
                    string txt = clipTxt.GetString() ?? "";
                    bool autoPaste = doc.RootElement.TryGetProperty("autoPaste", out var apEl) && apEl.ValueKind == JsonValueKind.True;
                    if (!string.IsNullOrWhiteSpace(txt)) ApplyPhoneClipboardToPc(state, txt, autoPaste);
                }
                else if (type == "phone_battery")
                {
                    int level = doc.RootElement.TryGetProperty("level", out var lvEl) && lvEl.TryGetInt32(out int lv) ? lv : -1;
                    bool charging = doc.RootElement.TryGetProperty("charging", out var chEl) && chEl.ValueKind == JsonValueKind.True;
                    string dev = doc.RootElement.TryGetProperty("device", out var dvEl) ? (dvEl.GetString() ?? "") : "";
                    if (level >= 0 && level <= 100)
                    {
                        lock (state.SyncRoot)
                        {
                            state.PhoneBatteryPercent = level;
                            state.PhoneBatteryCharging = charging;
                            if (!string.IsNullOrWhiteSpace(dev)) state.PhoneDeviceName = dev.Trim();
                            state.PhoneBatteryUpdatedMs = ConfigManager.GetTickMs();
                        }
                        IslandMainForm.InvokeOnUiThread(() => UI.AuxiliaryWindows.ForceRepaintAllWidgets(state));
                    }
                }
                else if (type == "request_sync")
                {
                    string syncPayload = JsonSerializer.Serialize(new
                    {
                        type = "sync",
                        state = JsonDocument.Parse(IosDeckWebApp.BuildStateJson(state)).RootElement,
                        clipboardHistory = BuildClipboardObjects(state)
                    });
                    SendWsTextFrame(conn, syncPayload);
                }
            }
            catch { }
        }

        public static void BroadcastSnapshot(GlobalAppState state, string reason = "update")
        {
            if (state == null || WsClients.IsEmpty) return;
            long now = Environment.TickCount64;
            if (reason == "tick" && (now - Volatile.Read(ref _lastBroadcastMs)) < 750) return;
            Volatile.Write(ref _lastBroadcastMs, now);

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    string payload = JsonSerializer.Serialize(new
                    {
                        type = "sync",
                        reason,
                        state = JsonDocument.Parse(IosDeckWebApp.BuildStateJson(state)).RootElement,
                        clipboardHistory = BuildClipboardObjects(state)
                    });
                    foreach (var conn in WsClients.Keys)
                    {
                        if (!conn.Closed) SendWsTextFrame(conn, payload);
                    }
                }
                catch { }
            });
        }

        private static void SendWsTextFrame(WsClientConn conn, string text)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(text ?? "");
            SendWsControlFrame(conn, 0x1, utf8);
        }

        private static void SendWsControlFrame(WsClientConn conn, byte opcode, byte[] payload)
        {
            if (conn.Closed) return;
            lock (conn.WriteLock)
            {
                if (conn.Closed) return;
                try
                {
                    int len = payload.Length;
                    byte b0 = (byte)(0x80 | (opcode & 0x0F));
                    if (len < 126)
                    {
                        conn.Stream.Write(new byte[] { b0, (byte)len }, 0, 2);
                    }
                    else if (len <= 65535)
                    {
                        conn.Stream.Write(new byte[] { b0, 126, (byte)(len >> 8), (byte)(len & 0xFF) }, 0, 4);
                    }
                    else
                    {
                        byte[] hdr = new byte[10];
                        hdr[0] = b0;
                        hdr[1] = 127;
                        ulong ulen = (ulong)len;
                        for (int i = 0; i < 8; ++i) hdr[9 - i] = (byte)((ulen >> (i * 8)) & 0xFF);
                        conn.Stream.Write(hdr, 0, 10);
                    }
                    if (len > 0) conn.Stream.Write(payload, 0, len);
                    conn.Stream.Flush();
                }
                catch
                {
                    conn.Closed = true;
                }
            }
        }

        private static byte[] ReadExact(NetworkStream ns, int count)
        {
            byte[] buf = new byte[count];
            int off = 0;
            while (off < count)
            {
                int n = ns.Read(buf, off, count - off);
                if (n <= 0) return null;
                off += n;
            }
            return buf;
        }

        private static bool TryReadHeaders(NetworkStream ns, out string headerText, out byte[] leftover)
        {
            headerText = "";
            leftover = Array.Empty<byte>();
            using var ms = new MemoryStream();
            byte[] buf = new byte[4096];
            while (ms.Length < 32768)
            {
                int n = ns.Read(buf, 0, buf.Length);
                if (n <= 0) break;
                ms.Write(buf, 0, n);
                byte[] cur = ms.GetBuffer();
                int len = (int)ms.Length;
                int sepIdx = -1;
                int sepLen = 4;
                for (int i = 0; i <= len - 4; ++i)
                {
                    if (cur[i] == '\r' && cur[i + 1] == '\n' && cur[i + 2] == '\r' && cur[i + 3] == '\n')
                    {
                        sepIdx = i;
                        sepLen = 4;
                        break;
                    }
                }
                if (sepIdx >= 0)
                {
                    headerText = Encoding.UTF8.GetString(cur, 0, sepIdx);
                    int rem = len - (sepIdx + sepLen);
                    if (rem > 0)
                    {
                        leftover = new byte[rem];
                        Buffer.BlockCopy(cur, sepIdx + sepLen, leftover, 0, rem);
                    }
                    return true;
                }
            }
            return false;
        }

        private static byte[] ReadFixedBody(NetworkStream ns, byte[] leftover, int contentLength)
        {
            if (contentLength <= 0) return Array.Empty<byte>();
            byte[] body = new byte[contentLength];
            int copied = 0;
            if (leftover != null && leftover.Length > 0)
            {
                copied = Math.Min(leftover.Length, contentLength);
                Buffer.BlockCopy(leftover, 0, body, 0, copied);
            }
            while (copied < contentLength)
            {
                int n = ns.Read(body, copied, contentLength - copied);
                if (n <= 0) break;
                copied += n;
            }
            if (copied < contentLength)
            {
                Array.Resize(ref body, copied);
            }
            return body;
        }

        private static void ParseQueryPairs(string q, Dictionary<string, string> dest)
        {
            if (string.IsNullOrEmpty(q)) return;
            foreach (string pair in q.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                if (eq <= 0) continue;
                string k = Uri.UnescapeDataString(pair.Substring(0, eq).Replace('+', ' '));
                string v = Uri.UnescapeDataString(pair.Substring(eq + 1).Replace('+', ' '));
                if (!string.IsNullOrEmpty(k)) dest[k] = v;
            }
        }

        private static void WriteResponse(NetworkStream ns, string status, string contentType, byte[] body, string extraHeaders = "")
        {
            string hdr =
                $"HTTP/1.1 {status}\r\n" +
                $"Content-Type: {contentType}\r\n" +
                $"Content-Length: {body.Length}\r\n" +
                "Access-Control-Allow-Origin: *\r\n" +
                "Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n" +
                "Access-Control-Allow-Headers: *\r\n" +
                "Access-Control-Allow-Private-Network: true\r\n" +
                "Connection: close\r\n" +
                $"{extraHeaders}\r\n";
            byte[] hBytes = Encoding.UTF8.GetBytes(hdr);
            ns.Write(hBytes, 0, hBytes.Length);
            if (body.Length > 0) ns.Write(body, 0, body.Length);
            ns.Flush();
        }
    }
}
