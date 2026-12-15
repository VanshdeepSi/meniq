using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenPixel.Core;
using OpenPixel.UI;
using Windows.Devices.Enumeration.Pnp;

namespace OpenPixel.Services
{
    /// <summary>
    /// Low-overhead async telemetry helper for iPhone-grade desktop widgets:
    /// - 60s cached Bluetooth accessory battery query via WinRT PnP DEVPKEY_Bluetooth_BatteryLevel
    /// - DST-aware world clock time resolution
    /// - Next upcoming custom countdown event resolution
    /// </summary>
    public static class IosWidgetTelemetryService
    {
        private const string DevPkeyBluetoothBattery = "{104EA319-6EE2-4701-9BD4-8DDBF38A06E8} 2";
        private static int _btScanRunning = 0;

        public static void EnsureBluetoothBatteriesFresh(GlobalAppState state, bool force = false)
        {
            if (state == null) return;
            long now = ConfigManager.GetTickMs();
            if (!force && state.LastBluetoothBatteryScanMs > 0 && (now - state.LastBluetoothBatteryScanMs) < 60_000)
                return;
            if (Interlocked.CompareExchange(ref _btScanRunning, 1, 0) != 0) return;

            state.LastBluetoothBatteryScanMs = now;
            _ = Task.Run(async () =>
            {
                var found = new List<BluetoothBatteryDevice>();
                try
                {
                    string[] props =
                    {
                        "System.ItemNameDisplay",
                        DevPkeyBluetoothBattery,
                        "System.Devices.Present"
                    };
                    var pnpList = await PnpObject.FindAllAsync(PnpObjectType.Device, props).AsTask().ConfigureAwait(false);
                    var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    foreach (var pnp in pnpList)
                    {
                        if (pnp?.Properties == null) continue;
                        if (pnp.Properties.TryGetValue("System.Devices.Present", out object presObj) &&
                            presObj is bool pres && !pres)
                            continue;

                        if (!pnp.Properties.TryGetValue(DevPkeyBluetoothBattery, out object batObj) || batObj == null)
                            continue;

                        int pct;
                        try { pct = Convert.ToInt32(batObj); }
                        catch { continue; }
                        if (pct < 0 || pct > 100) continue;

                        string rawName = pnp.Properties.TryGetValue("System.ItemNameDisplay", out object nmObj)
                            ? (nmObj?.ToString() ?? "")
                            : "";
                        if (string.IsNullOrWhiteSpace(rawName)) rawName = "Bluetooth Device";
                        string cleanName = rawName
                            .Replace(" Hands-Free AG Audio", "", StringComparison.OrdinalIgnoreCase)
                            .Replace(" Stereo", "", StringComparison.OrdinalIgnoreCase)
                            .Replace(" Avrcp Transport", "", StringComparison.OrdinalIgnoreCase)
                            .Trim();
                        if (string.IsNullOrWhiteSpace(cleanName)) cleanName = rawName;
                        if (!seenNames.Add(cleanName)) continue;

                        found.Add(new BluetoothBatteryDevice
                        {
                            Name = cleanName,
                            Percent = pct,
                            Charging = false,
                            IconKind = ClassifyDeviceIcon(cleanName)
                        });
                    }
                }
                catch { }
                finally
                {
                    try
                    {
                        lock (state.SyncRoot)
                        {
                            state.BluetoothBatteries.Clear();
                            state.BluetoothBatteries.AddRange(found);
                            state.LastBluetoothBatteryScanMs = ConfigManager.GetTickMs();
                        }
                        if (found.Count > 0)
                        {
                            IslandMainForm.InvokeOnUiThread(() => AuxiliaryWindows.ForceRepaintAllWidgets(state));
                        }
                    }
                    catch { }
                    Interlocked.Exchange(ref _btScanRunning, 0);
                }
            });
        }

        public static string ClassifyDeviceIcon(string name)
        {
            string n = (name ?? "").ToLowerInvariant();
            if (n.Contains("airpod") || n.Contains("buds") || n.Contains("earbud") || n.Contains("pod")) return "earbuds";
            if (n.Contains("headphone") || n.Contains("sony") || n.Contains("bose") || n.Contains("wh-") || n.Contains("qc") || n.Contains("beats") || n.Contains("audio")) return "headphones";
            if (n.Contains("mouse") || n.Contains("mx master") || n.Contains("viper") || n.Contains("deathadder") || n.Contains("logi")) return "mouse";
            if (n.Contains("keyboard") || n.Contains("keychron") || n.Contains("kbd")) return "keyboard";
            if (n.Contains("xbox") || n.Contains("dualsense") || n.Contains("controller") || n.Contains("gamepad")) return "gamepad";
            return "bluetooth";
        }

        public static DateTime GetTimeInZone(WorldClockZoneRecord zone, DateTime utcNow)
        {
            if (zone == null) return DateTime.Now;
            if (!string.IsNullOrWhiteSpace(zone.TimeZoneId))
            {
                try
                {
                    var tz = TimeZoneInfo.FindSystemTimeZoneById(zone.TimeZoneId);
                    return TimeZoneInfo.ConvertTimeFromUtc(utcNow, tz);
                }
                catch { }
            }
            return utcNow.AddHours(zone.FallbackOffsetHours);
        }

        public static string FormatZoneDeltaLabel(WorldClockZoneRecord zone, DateTime utcNow)
        {
            DateTime localNow = DateTime.Now;
            DateTime target = GetTimeInZone(zone, utcNow);
            double diffH = Math.Round((target - localNow).TotalMinutes / 30.0) * 0.5;
            if (Math.Abs(diffH) < 0.1) return "Today, +0h";
            string sign = diffH > 0 ? "+" : "-";
            double abs = Math.Abs(diffH);
            string hrsStr = (abs % 1.0) > 0.2 ? $"{(int)abs}h30" : $"{(int)abs}h";
            string dayStr = target.Date == localNow.Date ? "Today"
                          : (target.Date > localNow.Date ? "Tomorrow" : "Yesterday");
            return $"{dayStr}, {sign}{hrsStr}";
        }

        public static (string Title, string CountdownText, int DaysLeft, string ColorHex) ResolvePrimaryCountdown(GlobalAppState state)
        {
            var list = state?.Settings?.CustomCountdowns;
            DateTime now = DateTime.Now;
            if (list != null)
            {
                CountdownEventRecord best = null;
                DateTime bestDt = DateTime.MaxValue;
                foreach (var ev in list)
                {
                    if (ev == null || string.IsNullOrWhiteSpace(ev.TargetIso)) continue;
                    if (!DateTime.TryParse(ev.TargetIso, out DateTime dt)) continue;
                    if (dt < now.AddMinutes(-5)) continue;
                    if (dt < bestDt)
                    {
                        bestDt = dt;
                        best = ev;
                    }
                }
                if (best != null)
                {
                    TimeSpan rem = bestDt - now;
                    int days = (int)Math.Ceiling(rem.TotalDays);
                    string txt = rem.TotalDays >= 1.0
                        ? $"{(int)rem.TotalDays}d {rem.Hours}h"
                        : $"{Math.Max(0, (int)rem.TotalHours)}h {rem.Minutes}m";
                    return (string.IsNullOrWhiteSpace(best.Title) ? "Event" : best.Title, txt, Math.Max(0, days), best.ColorHex ?? "#0A84FF");
                }
            }

            // Sensible default real target: upcoming weekend (Saturday 09:00)
            int daysUntilSat = ((int)DayOfWeek.Saturday - (int)now.DayOfWeek + 7) % 7;
            if (daysUntilSat == 0 && now.Hour >= 9) daysUntilSat = 7;
            DateTime nextSat = now.Date.AddDays(daysUntilSat).AddHours(9);
            TimeSpan diff = nextSat - now;
            string label = diff.TotalHours < 24 ? $"{(int)diff.TotalHours}h {diff.Minutes}m" : $"{(int)diff.TotalDays}d {diff.Hours}h";
            return ("Weekend", label, Math.Max(0, (int)Math.Ceiling(diff.TotalDays)), "#30D158");
        }
    }
}
