using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using OpenPixel.Core;
using SkiaSharp;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace OpenPixel.Services
{
    /// <summary>
    /// Zero-bloat daily utilities:
    /// - 1-click File Magic (HEIC/WebP -> PNG/JPG, <1MB Compress, Multi-image -> PDF via SKDocument, WinRT OCR)
    /// - Smart URL tracking-parameter cleaner
    /// - Keep Awake (Caffeine) via SetThreadExecutionState
    /// </summary>
    public static class FileMagicService
    {
        [DllImport("kernel32.dll")]
        private static extern uint SetThreadExecutionState(uint esFlags);

        private const uint ES_SYSTEM_REQUIRED = 0x00000001u;
        private const uint ES_DISPLAY_REQUIRED = 0x00000002u;
        private const uint ES_CONTINUOUS = 0x80000000u;

        private static readonly object AwakeLock = new();
        public static bool IsKeepAwakeActive { get; private set; }
        public static int KeepAwakeRemainingSec { get; private set; } // -1 = indefinite

        public static string KeepAwakeShortLabel
        {
            get
            {
                if (!IsKeepAwakeActive) return "Awake";
                if (KeepAwakeRemainingSec < 0) return "Awake \u221E";
                int mins = Math.Max(1, (KeepAwakeRemainingSec + 59) / 60);
                return mins >= 60 ? $"{mins / 60}h{mins % 60:D2}" : $"{mins}m";
            }
        }

        public static void SetKeepAwakeMinutes(GlobalAppState state, int minutes, bool showToast = true)
        {
            lock (AwakeLock)
            {
                if (minutes == 0)
                {
                    IsKeepAwakeActive = false;
                    KeepAwakeRemainingSec = 0;
                    try { SetThreadExecutionState(ES_CONTINUOUS); } catch { }
                }
                else if (minutes < 0)
                {
                    IsKeepAwakeActive = true;
                    KeepAwakeRemainingSec = -1;
                    try { SetThreadExecutionState(ES_CONTINUOUS | ES_DISPLAY_REQUIRED | ES_SYSTEM_REQUIRED); } catch { }
                }
                else
                {
                    IsKeepAwakeActive = true;
                    KeepAwakeRemainingSec = minutes * 60;
                    try { SetThreadExecutionState(ES_CONTINUOUS | ES_DISPLAY_REQUIRED | ES_SYSTEM_REQUIRED); } catch { }
                }
            }
            if (state != null && showToast)
            {
                string title = IsKeepAwakeActive ? "Keep Awake ON" : "Keep Awake OFF";
                string sub = !IsKeepAwakeActive
                    ? "Normal display sleep restored"
                    : (KeepAwakeRemainingSec < 0 ? "Active indefinitely" : $"Preventing sleep for {minutes} min");
                ShowToast(state, title, sub, IsKeepAwakeActive ? Color.FromArgb(255, 255, 214, 10) : Color.FromArgb(255, 160, 164, 174));
            }
            WindowsSystemHooks.RequestUiWake();
        }

        public static void CycleKeepAwake(GlobalAppState state)
        {
            int nextMin = !IsKeepAwakeActive ? 30
                : (KeepAwakeRemainingSec > 0 && KeepAwakeRemainingSec <= 35 * 60) ? 60
                : (KeepAwakeRemainingSec > 0 && KeepAwakeRemainingSec <= 70 * 60) ? 120
                : (KeepAwakeRemainingSec > 0) ? -1
                : 0;
            SetKeepAwakeMinutes(state, nextMin, showToast: true);
        }

        public static void TickKeepAwake1Hz(GlobalAppState state)
        {
            bool expired = false;
            lock (AwakeLock)
            {
                if (!IsKeepAwakeActive || KeepAwakeRemainingSec <= 0) return;
                KeepAwakeRemainingSec--;
                if (KeepAwakeRemainingSec <= 0)
                {
                    IsKeepAwakeActive = false;
                    KeepAwakeRemainingSec = 0;
                    expired = true;
                    try { SetThreadExecutionState(ES_CONTINUOUS); } catch { }
                }
            }
            if (expired && state != null)
            {
                ShowToast(state, "Keep Awake ended", "Display sleep timer finished", Color.FromArgb(255, 160, 164, 174));
                WindowsSystemHooks.RequestUiWake();
            }
        }

        public static bool CurrentThreadExecutionAllowsSleep()
        {
            return !IsKeepAwakeActive;
        }

        private static readonly HashSet<string> TrackingParams = new(StringComparer.OrdinalIgnoreCase)
        {
            "fbclid", "gclid", "dclid", "gbraid", "wbraid", "msclkid", "mc_cid", "mc_eid",
            "igshid", "igsh", "si", "ref", "ref_", "feature", "_hsenc", "_hsmi", "yclid",
            "spm", "scm", "trk", "trkInfo", "share_id", "s", "t_id"
        };

        public static bool TryCleanTrackingUrl(string raw, out string cleanUrl)
        {
            cleanUrl = raw ?? "";
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string trimmed = raw.Trim();
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri uri)) return false;
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;

            string path = uri.AbsolutePath;
            // Strip Amazon /ref=... path tail
            path = Regex.Replace(path, @"/ref=[^/?#]+", "", RegexOptions.IgnoreCase);
            if (string.IsNullOrEmpty(path)) path = "/";

            var keptParams = new List<string>();
            string q = (uri.Query ?? "").TrimStart('?');
            bool changed = !string.Equals(path, uri.AbsolutePath, StringComparison.Ordinal);

            if (!string.IsNullOrEmpty(q))
            {
                foreach (string part in q.Split('&', StringSplitOptions.RemoveEmptyEntries))
                {
                    int eq = part.IndexOf('=');
                    string key = eq >= 0 ? Uri.UnescapeDataString(part.Substring(0, eq)) : Uri.UnescapeDataString(part);
                    if (key.StartsWith("utm_", StringComparison.OrdinalIgnoreCase) || TrackingParams.Contains(key))
                    {
                        changed = true;
                        continue;
                    }
                    keptParams.Add(part);
                }
            }

            if (!changed) return false;
            var ub = new UriBuilder(uri)
            {
                Path = path,
                Query = keptParams.Count > 0 ? string.Join("&", keptParams) : ""
            };
            cleanUrl = ub.Uri.AbsoluteUri;
            return !string.Equals(cleanUrl, trimmed, StringComparison.Ordinal);
        }

        private static async Task<SKBitmap> DecodeAnyImageAsync(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            try
            {
                SKBitmap bmp = SKBitmap.Decode(path);
                if (bmp != null) return bmp;
            }
            catch { }

            // WinRT WIC fallback (handles HEIC/HEIF when Windows HEIF Image Extensions are installed)
            try
            {
                using var fs = File.OpenRead(path);
                using var ras = fs.AsRandomAccessStream();
                var decoder = await BitmapDecoder.CreateAsync(ras).AsTask().ConfigureAwait(false);
                using var sw = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied).AsTask().ConfigureAwait(false);
                int w = sw.PixelWidth;
                int h = sw.PixelHeight;
                if (w <= 0 || h <= 0) return null;
                byte[] pixels = new byte[w * h * 4];
                sw.CopyToBuffer(pixels.AsBuffer());
                var skBmp = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
                Marshal.Copy(pixels, 0, skBmp.GetPixels(), pixels.Length);
                return skBmp;
            }
            catch
            {
                return null;
            }
        }

        public static async Task<string> ConvertImageAsync(GlobalAppState state, string srcPath, string targetExt)
        {
            if (state == null || string.IsNullOrWhiteSpace(srcPath) || !File.Exists(srcPath)) return "";
            string ext = (targetExt ?? ".png").Trim().ToLowerInvariant();
            if (!ext.StartsWith(".")) ext = "." + ext;
            bool isPng = ext == ".png";
            string outExt = isPng ? ".png" : ".jpg";

            using var bmp = await DecodeAnyImageAsync(srcPath).ConfigureAwait(false);
            if (bmp == null)
            {
                ShowToast(state, "Unsupported image", Path.GetFileName(srcPath), Color.FromArgb(255, 255, 69, 58));
                return "";
            }

            string outDir = ConfigManager.GetPhoneShelfStagingDirectory();
            string baseName = SanitizeFileBase(Path.GetFileNameWithoutExtension(srcPath));
            string outPath = Path.Combine(outDir, $"{baseName}_{DateTime.Now:HHmmss}{outExt}");
            using (var img = SKImage.FromBitmap(bmp))
            using (var encoded = img.Encode(isPng ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg, isPng ? 100 : 94))
            {
                if (encoded == null) return "";
                File.WriteAllBytes(outPath, encoded.ToArray());
            }

            PushGeneratedOutputToShelf(state, outPath, copyToClipboard: true, $"Converted \u2192 {outExt.TrimStart('.').ToUpperInvariant()}");
            return outPath;
        }

        public static async Task<string> CompressImageUnder1MbAsync(GlobalAppState state, string srcPath)
        {
            if (state == null || string.IsNullOrWhiteSpace(srcPath) || !File.Exists(srcPath)) return "";
            using var orig = await DecodeAnyImageAsync(srcPath).ConfigureAwait(false);
            if (orig == null) return "";

            const int maxBytes = 980_000;
            int[] maxEdges = { Math.Max(orig.Width, orig.Height), 2400, 1920, 1440, 1080 };
            int[] qualities = { 90, 80, 70, 58, 46 };
            byte[] finalBytes = null;

            foreach (int edgeCap in maxEdges)
            {
                if (edgeCap <= 0) continue;
                SKBitmap candidate = orig;
                bool ownsCandidate = false;
                int maxCur = Math.Max(orig.Width, orig.Height);
                if (maxCur > edgeCap)
                {
                    float s = edgeCap / (float)maxCur;
                    int nw = Math.Max(64, (int)Math.Round(orig.Width * s));
                    int nh = Math.Max(64, (int)Math.Round(orig.Height * s));
                    candidate = orig.Resize(new SKImageInfo(nw, nh, SKColorType.Bgra8888, SKAlphaType.Premul), SKSamplingOptions.Default);
                    ownsCandidate = candidate != null;
                }
                if (candidate == null) continue;
                try
                {
                    using var img = SKImage.FromBitmap(candidate);
                    foreach (int q in qualities)
                    {
                        using var data = img.Encode(SKEncodedImageFormat.Jpeg, q);
                        if (data == null) continue;
                        if (data.Size <= maxBytes || (edgeCap == 1080 && q == 46))
                        {
                            finalBytes = data.ToArray();
                            break;
                        }
                    }
                    if (finalBytes != null) break;
                }
                finally
                {
                    if (ownsCandidate) candidate.Dispose();
                }
            }

            if (finalBytes == null || finalBytes.Length == 0) return "";
            string outDir = ConfigManager.GetPhoneShelfStagingDirectory();
            string baseName = SanitizeFileBase(Path.GetFileNameWithoutExtension(srcPath));
            string outPath = Path.Combine(outDir, $"{baseName}_compressed_{DateTime.Now:HHmmss}.jpg");
            File.WriteAllBytes(outPath, finalBytes);

            int kb = Math.Max(1, finalBytes.Length / 1024);
            PushGeneratedOutputToShelf(state, outPath, copyToClipboard: true, $"Compressed ({kb} KB)");
            return outPath;
        }

        public static async Task<string> ImagesToSinglePdfAsync(GlobalAppState state, IReadOnlyList<string> imagePaths)
        {
            if (state == null || imagePaths == null || imagePaths.Count == 0) return "";
            string outDir = ConfigManager.GetPhoneShelfStagingDirectory();
            string firstBase = SanitizeFileBase(Path.GetFileNameWithoutExtension(imagePaths[0]));
            string outPath = Path.Combine(outDir, $"{firstBase}_merged_{DateTime.Now:HHmmss}.pdf");

            int pageCount = 0;
            using (var doc = SKDocument.CreatePdf(outPath))
            {
                if (doc == null) return "";
                foreach (string p in imagePaths)
                {
                    using var bmp = await DecodeAnyImageAsync(p).ConfigureAwait(false);
                    if (bmp == null || bmp.Width <= 0 || bmp.Height <= 0) continue;

                    bool landscape = bmp.Width > bmp.Height * 1.15f;
                    float pageW = landscape ? 842.0f : 595.0f;
                    float pageH = landscape ? 595.0f : 842.0f;
                    const float margin = 24.0f;
                    float availW = pageW - margin * 2.0f;
                    float availH = pageH - margin * 2.0f;
                    float scale = Math.Min(availW / bmp.Width, availH / bmp.Height);
                    float drawW = bmp.Width * scale;
                    float drawH = bmp.Height * scale;
                    float dx = (pageW - drawW) * 0.5f;
                    float dy = (pageH - drawH) * 0.5f;

                    using var canvas = doc.BeginPage(pageW, pageH);
                    canvas.Clear(SKColors.White);
                    using var pageImg = SKImage.FromBitmap(bmp);
                    canvas.DrawImage(pageImg, new SKRect(dx, dy, dx + drawW, dy + drawH), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
                    doc.EndPage();
                    pageCount++;
                }
                doc.Close();
            }

            if (pageCount == 0)
            {
                try { if (File.Exists(outPath)) File.Delete(outPath); } catch { }
                return "";
            }

            PushGeneratedOutputToShelf(state, outPath, copyToClipboard: true, $"Created PDF ({pageCount} {(pageCount == 1 ? "page" : "pages")})");
            return outPath;
        }

        public static async Task<string> ExtractOcrToClipboardAsync(GlobalAppState state, string imgPath)
        {
            if (state == null || string.IsNullOrWhiteSpace(imgPath) || !File.Exists(imgPath)) return "";
            try
            {
                var engine = OcrEngine.TryCreateFromUserProfileLanguages();
                if (engine == null)
                {
                    ShowToast(state, "OCR unavailable", "No Windows OCR language pack installed", Color.FromArgb(255, 245, 166, 35));
                    return "";
                }
                using var fs = File.OpenRead(imgPath);
                using var ras = fs.AsRandomAccessStream();
                var decoder = await BitmapDecoder.CreateAsync(ras).AsTask().ConfigureAwait(false);
                using var swBmp = await decoder.GetSoftwareBitmapAsync().AsTask().ConfigureAwait(false);
                var result = await engine.RecognizeAsync(swBmp).AsTask().ConfigureAwait(false);
                string text = (result?.Text ?? "").Trim();
                if (string.IsNullOrEmpty(text))
                {
                    ShowToast(state, "No text found", Path.GetFileName(imgPath), Color.FromArgb(255, 160, 164, 174));
                    return "";
                }

                IslandMainForm.InvokeOnUiThread(() =>
                {
                    try { Clipboard.SetText(text); } catch { }
                });
                ShowToast(state, "OCR text copied", $"{text.Length} chars ready to paste", Color.FromArgb(255, 48, 209, 88));
                return text;
            }
            catch
            {
                return "";
            }
        }

        private static void PushGeneratedOutputToShelf(GlobalAppState state, string outPath, bool copyToClipboard, string toastTitle)
        {
            if (string.IsNullOrWhiteSpace(outPath) || !File.Exists(outPath)) return;
            long size = 0;
            try { size = new FileInfo(outPath).Length; } catch { }
            string ext = Path.GetExtension(outPath).ToLowerInvariant();
            bool isImg = ext is ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" or ".gif";

            lock (state.SyncRoot)
            {
                state.ShelfFiles.Insert(0, new ShelfFileItem
                {
                    FullPath = outPath,
                    DisplayName = Path.GetFileName(outPath),
                    Extension = ext,
                    FileSize = size,
                    IsImage = isImg,
                    Selected = false,
                    Origin = ShelfItemOrigin.PhoneUpload,
                    AddedUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                });
            }

            if (copyToClipboard)
            {
                IslandMainForm.InvokeOnUiThread(() =>
                {
                    try
                    {
                        var sc = new StringCollection { outPath };
                        WindowsSystemHooks.SuppressNextClipboardUpdate();
                        Clipboard.SetFileDropList(sc);
                    }
                    catch { }
                });
            }

            ShowToast(state, $"\u2726 {toastTitle}", Path.GetFileName(outPath), Color.FromArgb(255, 43, 228, 234));
            MeniqLinkProtocol.BroadcastSnapshot(state, "shelf");
            WindowsSystemHooks.RequestUiWake();
        }

        public static void AttachFileMagicToShelfMenu(ContextMenuStrip menu, GlobalAppState state, ShelfFileItem item, int index)
        {
            if (menu == null || state == null || item == null) return;
            var magicRoot = new ToolStripMenuItem("\u2726 File Magic Actions");
            PopulateMagicItems(magicRoot.DropDownItems, state, item);
            menu.Items.Add(magicRoot);
        }

        public static void ShowFileMagicPopup(Control owner, GlobalAppState state, ShelfFileItem item, Point screenPt)
        {
            if (owner == null || state == null || item == null) return;
            var menu = new ContextMenuStrip
            {
                ShowImageMargin = false,
                ForeColor = Color.FromArgb(245, 245, 250),
                BackColor = Color.FromArgb(245, 18, 20, 26),
                Font = new Font("Segoe UI", 9.5f, FontStyle.Regular)
            };
            PopulateMagicItems(menu.Items, state, item);
            menu.Closed += (_, _) =>
            {
                try { owner.BeginInvoke(new Action(() => menu.Dispose())); } catch { }
            };
            menu.Show(screenPt);
        }

        private static void PopulateMagicItems(ToolStripItemCollection items, GlobalAppState state, ShelfFileItem item)
        {
            string ext = (item.Extension ?? Path.GetExtension(item.FullPath)).ToLowerInvariant();
            bool isImg = item.IsImage || ext is ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" or ".gif" or ".heic" or ".heif";

            if (isImg)
            {
                items.Add("Convert to PNG", null, (_, _) => _ = ConvertImageAsync(state, item.FullPath, ".png"));
                items.Add("Convert to JPG", null, (_, _) => _ = ConvertImageAsync(state, item.FullPath, ".jpg"));
                items.Add("Smart Compress (< 1 MB)", null, (_, _) => _ = CompressImageUnder1MbAsync(state, item.FullPath));
                items.Add("Extract Text (OCR)", null, (_, _) => _ = ExtractOcrToClipboardAsync(state, item.FullPath));

                var selImgs = GetSelectedImagePaths(state, item.FullPath);
                string pdfLabel = selImgs.Count > 1 ? $"Combine {selImgs.Count} Images \u2192 Single PDF" : "Convert Image \u2192 PDF";
                items.Add(pdfLabel, null, (_, _) => _ = ImagesToSinglePdfAsync(state, selImgs));
            }
            items.Add("Beam to iPhone (meniq Link)", null, (_, _) =>
            {
                state.SendToPhoneUrl = $"http://{state.LocalPrivateIp}:{state.Settings.PcDeckPort}/shelf";
                state.SendToPhoneQrActive = true;
                UI.PhoneTransferQrWindow.ShowFor(state);
            });
        }

        private static List<string> GetSelectedImagePaths(GlobalAppState state, string fallbackPath)
        {
            var list = new List<string>();
            lock (state.SyncRoot)
            {
                foreach (var f in state.ShelfFiles)
                {
                    if (f != null && f.Selected && f.IsImage && File.Exists(f.FullPath))
                        list.Add(f.FullPath);
                }
            }
            if (list.Count == 0 && File.Exists(fallbackPath))
                list.Add(fallbackPath);
            return list;
        }

        private static string SanitizeFileBase(string name)
        {
            var sb = new StringBuilder();
            foreach (char c in (name ?? "file"))
            {
                if (char.IsLetterOrDigit(c) || c == '-' || c == '_') sb.Append(c);
                else if (sb.Length > 0 && sb[^1] != '_') sb.Append('_');
            }
            string res = sb.ToString().Trim('_');
            return string.IsNullOrEmpty(res) ? "magic" : (res.Length > 36 ? res.Substring(0, 36) : res);
        }

        private static void ShowToast(GlobalAppState state, string title, string subtitle, Color accent)
        {
            if (state == null) return;
            lock (state.SyncRoot)
            {
                long nowMs = ConfigManager.GetTickMs();
                state.ToastPopupType = TopPopupType.Notice;
                state.ToastTitle = title;
                state.ToastSubtitle = subtitle;
                state.ToastAppName = "File Magic";
                state.ToastAccent = accent;
                state.ToastIsReminder = false;
                state.ToastStartMs = nowMs;
                state.ToastExpireMs = nowMs + 2200;
                state.ToastActive = true;
            }
            WindowsSystemHooks.RequestUiWake();
        }
    }
}
