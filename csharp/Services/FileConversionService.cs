using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using OpenPixel.Core;
using SkiaSharp;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;

namespace OpenPixel.Services
{
    // Real file conversion backend:
    // - Images: PNG, JPG, JPEG, ICO (valid PNG-in-ICO), WEBP (SkiaSharp), BMP, GIF
    // - Videos: MP4, MKV, WEBM, MOV, GIF, MP3 via FFmpeg
    // - PDF: PNG, JPG via Windows.Data.Pdf
    public static class FileConversionService
    {
        public static readonly string[] ImageFormats = { "PNG", "JPG", "JPEG", "ICO", "WEBP", "BMP", "PDF" };
        public static readonly string[] VideoFormats = { "MP4", "MKV", "WEBM", "MOV", "GIF", "MP3" };
        public static readonly string[] AudioFormats = { "MP3", "WAV", "FLAC", "OGG", "M4A" };
        public static readonly string[] Formats = ImageFormats;

        private static readonly HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif", ".ico", ".tif", ".tiff", ".heic", ".heif"
        };

        private static readonly HashSet<string> VideoExts = new(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".mkv", ".webm", ".mov", ".avi", ".wmv", ".flv", ".m4v", ".ts"
        };

        private static readonly HashSet<string> AudioExts = new(StringComparer.OrdinalIgnoreCase)
        {
            ".mp3", ".wav", ".flac", ".ogg", ".m4a", ".aac", ".wma"
        };

        private static readonly HashSet<string> DataTextExts = new(StringComparer.OrdinalIgnoreCase)
        {
            ".json", ".txt", ".md", ".csv", ".tsv", ".xml", ".yaml", ".yml", ".html", ".htm"
        };

        public static string GetFileCategory(string source)
        {
            if (string.IsNullOrWhiteSpace(source)) return "";
            string ext = Path.GetExtension(source);
            if (ImageExts.Contains(ext)) return "Image";
            if (VideoExts.Contains(ext)) return "Video";
            if (AudioExts.Contains(ext)) return "Audio";
            if (DataTextExts.Contains(ext)) return "Text";
            if (ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase)) return "PDF";
            if (ext.Equals(".zip", StringComparison.OrdinalIgnoreCase)) return "Archive";
            return "";
        }

        public static string[] FormatsFor(string source)
        {
            if (string.IsNullOrWhiteSpace(source)) return ImageFormats;
            string ext = Path.GetExtension(source).TrimStart('.').ToLowerInvariant();
            string cat = GetFileCategory(source);
            string[] pool = cat switch
            {
                "Video" => VideoFormats,
                "Audio" => AudioFormats,
                "PDF" => new[] { "PNG", "JPG" },
                "Archive" => new[] { "EXTRACT", "UNZIP" },
                "Text" => ext switch
                {
                    "json" => new[] { "TXT", "CSV", "XML", "YAML" },
                    "txt" => new[] { "JSON", "MD", "HTML", "CSV" },
                    "md" => new[] { "TXT", "HTML" },
                    "csv" => new[] { "JSON", "TXT", "TSV" },
                    "tsv" => new[] { "CSV", "JSON", "TXT" },
                    "xml" => new[] { "JSON", "TXT" },
                    "yaml" or "yml" => new[] { "JSON", "TXT" },
                    "html" or "htm" => new[] { "TXT", "MD" },
                    _ => new[] { "TXT", "JSON" }
                },
                _ => ImageFormats
            };
            var filtered = pool.Where(f => !f.Equals(ext, StringComparison.OrdinalIgnoreCase)).ToArray();
            return filtered.Length > 0 ? filtered : pool;
        }

        public static string[] FormatsFor(string[] sources)
        {
            if (sources == null || sources.Length == 0) return ImageFormats;
            if (sources.Length == 1) return FormatsFor(sources[0]);
            bool allImages = sources.All(s => GetFileCategory(s) == "Image");
            if (allImages) return new[] { "PDF", "ZIP", "PNG", "JPG", "WEBP" };
            return new[] { "ZIP" };
        }

        private static string FallbackConvertedFolder()
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Downloads", "meniq", "Converted");
            try { Directory.CreateDirectory(dir); } catch { }
            return dir;
        }

        public static string DefaultOutputFolder(GlobalAppState state, string sourcePath = null)
        {
            string folder = state?.Settings?.FileConversionOutputFolder;
            if (string.IsNullOrWhiteSpace(folder))
            {
                if (!string.IsNullOrWhiteSpace(sourcePath))
                {
                    string srcDir = Path.GetDirectoryName(sourcePath);
                    if (!string.IsNullOrEmpty(srcDir) && Directory.Exists(srcDir))
                        return srcDir;
                }
                folder = Path.Combine(ConfigManager.GetCapturesDirectory(state?.Settings), "Conversions");
            }
            try { Directory.CreateDirectory(folder); } catch { }
            return folder;
        }

        public static void ConvertFromRadial(GlobalAppState state, string sourcePath, string format)
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath)) return;
            ConvertFromRadialMulti(state, new[] { sourcePath }, format);
        }

        public static void ConvertFromRadialMulti(GlobalAppState state, string[] sources, string format)
        {
            if (state == null || sources == null || sources.Length == 0) return;
            var valid = sources.Where(s => !string.IsNullOrWhiteSpace(s) && File.Exists(s)).ToArray();
            if (valid.Length == 0) return;

            string primary = valid[0];
            string folder = DefaultOutputFolder(state, primary);
            int quality = Math.Clamp(state.Settings.FileConversionQuality, 1, 100);
            int maxDim = Math.Max(0, state.Settings.FileConversionMaxDimension);
            string labelName = valid.Length == 1 ? Path.GetFileName(primary) : $"{valid.Length} files";

            ShowToast(state, "Converting file", $"{labelName} → {format}", Color.FromArgb(255, 88, 166, 255));

            _ = Task.Run(async () =>
            {
                try
                {
                    string output = await ExecuteRadialConvertAsync(state, valid, format, folder, quality, maxDim).ConfigureAwait(false);
                    lock (state.SyncRoot)
                    {
                        state.Conversion.SourcePath = primary;
                        state.Conversion.TargetFormat = format;
                        state.Conversion.LastOutputPath = output;
                        state.Conversion.Error = "";
                        state.Conversion.Status = "Converted to " + Path.GetFileName(output);
                    }
                    ShowToast(state, "Conversion complete", Path.GetFileName(output), Color.FromArgb(255, 48, 209, 88));
                }
                catch (UnauthorizedAccessException)
                {
                    try
                    {
                        string safeFolder = FallbackConvertedFolder();
                        string output = await ExecuteRadialConvertAsync(state, valid, format, safeFolder, quality, maxDim).ConfigureAwait(false);
                        lock (state.SyncRoot)
                        {
                            state.Conversion.SourcePath = primary;
                            state.Conversion.TargetFormat = format;
                            state.Conversion.LastOutputPath = output;
                            state.Conversion.Error = "";
                            state.Conversion.Status = "Saved to Downloads\\meniq\\Converted";
                        }
                        ShowToast(state, "Saved to Converted folder", Path.GetFileName(output), Color.FromArgb(255, 48, 209, 88));
                    }
                    catch (Exception ex2)
                    {
                        lock (state.SyncRoot) { state.Conversion.Error = ex2.Message; }
                        ShowToast(state, "Conversion failed", ex2.Message, Color.FromArgb(255, 255, 69, 58));
                    }
                }
                catch (Exception ex)
                {
                    lock (state.SyncRoot) { state.Conversion.Error = ex.Message; }
                    ShowToast(state, "Conversion failed", ex.Message, Color.FromArgb(255, 255, 69, 58));
                }
            });
        }

        private static async Task<string> ExecuteRadialConvertAsync(
            GlobalAppState state, string[] valid, string format, string folder, int quality, int maxDim)
        {
            string fmt = (format ?? "").Trim().ToUpperInvariant();
            if (fmt == "ZIP")
                return CreateZipArchive(valid, folder);
            if (fmt == "PDF" && valid.All(s => GetFileCategory(s) == "Image"))
                return ConvertImagesToPdf(valid, folder, maxDim);

            if (valid.Length > 1)
            {
                string lastOut = "";
                foreach (string src in valid)
                    lastOut = ConvertImage(src, fmt, folder, quality, maxDim);
                return lastOut;
            }

            string sourcePath = valid[0];
            string cat = GetFileCategory(sourcePath);
            if (cat == "Video" || cat == "Audio")
                return await ConvertVideoAsync(state, sourcePath, fmt, folder).ConfigureAwait(false);
            if (cat == "Text")
                return ConvertTextOrData(sourcePath, fmt, folder);
            if (cat == "Archive")
                return fmt == "EXTRACT"
                    ? ExtractZipHere(sourcePath, folder)
                    : ExtractZipArchive(sourcePath, folder);
            if (cat == "PDF")
                return await ConvertPdfAsync(state, sourcePath, fmt, folder, quality, maxDim).ConfigureAwait(false);
            return ConvertImage(sourcePath, fmt, folder, quality, maxDim);
        }

        private static void ShowToast(GlobalAppState state, string title, string sub, Color accent)
        {
            lock (state.SyncRoot)
            {
                state.ToastPopupType = TopPopupType.Notice;
                state.ToastTitle = title;
                state.ToastSubtitle = sub;
                state.ToastAccent = accent;
                state.ToastIsReminder = false;
                state.ToastActive = true;
                state.ToastExpireMs = ConfigManager.GetTickMs() + 4500;
            }
            WindowsSystemHooks.RequestUiWake();
        }

        private static string _cachedFfmpegPath;
        private static long _lastFfmpegProbeMs;

        public static string FindFfmpeg()
        {
            long nowMs = Environment.TickCount64;
            if (_cachedFfmpegPath != null && (_cachedFfmpegPath.Length > 0 || (nowMs - _lastFfmpegProbeMs) < 15_000))
                return _cachedFfmpegPath;
            _lastFfmpegProbeMs = nowMs;
            try
            {
                string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
                foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                {
                    string candidate = Path.Combine(dir.Trim(), "ffmpeg.exe");
                    if (File.Exists(candidate)) return _cachedFfmpegPath = candidate;
                }
                string localBin = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "meniq", "bin", "ffmpeg.exe");
                if (File.Exists(localBin)) return _cachedFfmpegPath = localBin;
                string localTool = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "meniq", "tools", "ffmpeg.exe");
                if (File.Exists(localTool)) return _cachedFfmpegPath = localTool;
                string wingetLinks = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links", "ffmpeg.exe");
                if (File.Exists(wingetLinks)) return _cachedFfmpegPath = wingetLinks;
            }
            catch { }
            return _cachedFfmpegPath = "";
        }

        public static async Task<string> EnsureFfmpegAsync(GlobalAppState state)
        {
            string existing = FindFfmpeg();
            if (!string.IsNullOrEmpty(existing)) return existing;

            string binDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "meniq", "bin");
            Directory.CreateDirectory(binDir);
            string targetExe = Path.Combine(binDir, "ffmpeg.exe");
            if (File.Exists(targetExe)) return targetExe;

            if (state != null)
                ShowToast(state, "Downloading FFmpeg…", "One-time setup for video/audio conversion", Color.FromArgb(255, 88, 166, 255));

            string tempZip = Path.Combine(Path.GetTempPath(), "meniq-ffmpeg-" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromMinutes(3) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("meniq/1.0");
                using var resp = await http.GetAsync("https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip", System.Net.Http.HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();
                await using (var fs = File.Create(tempZip))
                    await resp.Content.CopyToAsync(fs).ConfigureAwait(false);

                using var arc = System.IO.Compression.ZipFile.OpenRead(tempZip);
                var entry = arc.Entries.FirstOrDefault(e => e.Name.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase));
                if (entry == null) throw new InvalidOperationException("ffmpeg.exe not found in archive.");
                string tmpExe = targetExe + ".tmp";
                await using (var es = entry.Open())
                await using (var outFs = File.Create(tmpExe))
                    await es.CopyToAsync(outFs).ConfigureAwait(false);
                File.Move(tmpExe, targetExe, overwrite: true);
                return targetExe;
            }
            finally
            {
                try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
            }
        }

        public static Task<string> ConvertVideoAsync(string source, string format, string outputFolder)
            => ConvertVideoAsync(null, source, format, outputFolder);

        public static async Task<string> ConvertVideoAsync(GlobalAppState state, string source, string format, string outputFolder)
        {
            string ffmpeg = await EnsureFfmpegAsync(state).ConfigureAwait(false);
            if (string.IsNullOrEmpty(ffmpeg))
                throw new InvalidOperationException("FFmpeg not found.");

            Directory.CreateDirectory(outputFolder);
            string fmt = (format ?? "mp4").Trim().ToLowerInvariant();
            string ext = "." + fmt;
            string output = UniquePath(Path.Combine(outputFolder, Path.GetFileNameWithoutExtension(source) + ext));

            string args = fmt switch
            {
                "mp4" => $"-y -i \"{source}\" -c:v libx264 -preset fast -crf 22 -c:a aac \"{output}\"",
                "mkv" => $"-y -i \"{source}\" -c:v libx264 -preset fast -crf 22 -c:a aac \"{output}\"",
                "mov" => $"-y -i \"{source}\" -c:v libx264 -preset fast -crf 22 -c:a aac \"{output}\"",
                "webm" => $"-y -i \"{source}\" -c:v libvpx-vp9 -crf 32 -b:v 0 -c:a libopus \"{output}\"",
                "gif" => $"-y -i \"{source}\" -vf \"fps=15,scale=640:-1:flags=lanczos\" \"{output}\"",
                "mp3" => $"-y -i \"{source}\" -vn -c:a libmp3lame -q:a 2 \"{output}\"",
                "wav" => $"-y -i \"{source}\" -vn -c:a pcm_s16le \"{output}\"",
                "flac" => $"-y -i \"{source}\" -vn -c:a flac \"{output}\"",
                "ogg" => $"-y -i \"{source}\" -vn -c:a libvorbis -q:a 4 \"{output}\"",
                "m4a" => $"-y -i \"{source}\" -vn -c:a aac -b:a 192k \"{output}\"",
                _ => $"-y -i \"{source}\" \"{output}\""
            };

            var psi = new ProcessStartInfo
            {
                FileName = ffmpeg,
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Could not start FFmpeg.");
            string err = await proc.StandardError.ReadToEndAsync().ConfigureAwait(false);
            await proc.WaitForExitAsync().ConfigureAwait(false);
            if (proc.ExitCode != 0 || !File.Exists(output))
                throw new InvalidOperationException("FFmpeg conversion failed (exit " + proc.ExitCode + ").");
            return output;
        }

        public static string ExtractZipHere(string source, string outputFolder)
        {
            Directory.CreateDirectory(outputFolder);
            System.IO.Compression.ZipFile.ExtractToDirectory(source, outputFolder, overwriteFiles: true);
            return outputFolder;
        }

        public static string CreateZipArchive(string[] sources, string outputFolder)
        {
            Directory.CreateDirectory(outputFolder);
            string baseName = sources.Length == 1
                ? Path.GetFileNameWithoutExtension(sources[0])
                : Path.GetFileNameWithoutExtension(sources[0]) + "-bundle";
            string zipPath = UniquePath(Path.Combine(outputFolder, baseName + ".zip"));
            using var arc = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create);
            foreach (string src in sources)
            {
                if (!File.Exists(src)) continue;
                var entry = arc.CreateEntry(Path.GetFileName(src), System.IO.Compression.CompressionLevel.Optimal);
                using var es = entry.Open();
                using var fs = File.OpenRead(src);
                fs.CopyTo(es);
            }
            return zipPath;
        }

        public static string ConvertImagesToPdf(string[] sources, string outputFolder, int maxDimension)
        {
            Directory.CreateDirectory(outputFolder);
            string baseName = sources.Length == 1
                ? Path.GetFileNameWithoutExtension(sources[0])
                : Path.GetFileNameWithoutExtension(sources[0]) + "-merged";
            string pdfPath = UniquePath(Path.Combine(outputFolder, baseName + ".pdf"));
            using var doc = SKDocument.CreatePdf(pdfPath);
            foreach (string src in sources)
            {
                string norm = NormalizeForGdi(src);
                try
                {
                    using var stream = File.OpenRead(norm);
                    using var bmp = SKBitmap.Decode(stream);
                    if (bmp == null) continue;
                    float w = bmp.Width;
                    float h = bmp.Height;
                    if (maxDimension > 0 && Math.Max(w, h) > maxDimension)
                    {
                        float s = maxDimension / Math.Max(w, h);
                        w *= s;
                        h *= s;
                    }
                    using var canvas = doc.BeginPage(w, h);
                    canvas.DrawBitmap(bmp, new SKRect(0, 0, w, h), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
                    doc.EndPage();
                }
                finally
                {
                    if (!string.Equals(norm, src, StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Delete(norm); } catch { }
                    }
                }
            }
            doc.Close();
            return pdfPath;
        }

        public static string ExtractZipArchive(string source, string outputFolder)
        {
            Directory.CreateDirectory(outputFolder);
            string dest = Path.Combine(outputFolder, Path.GetFileNameWithoutExtension(source));
            int n = 1;
            string unique = dest;
            while (Directory.Exists(unique)) unique = $"{dest} ({++n})";
            System.IO.Compression.ZipFile.ExtractToDirectory(source, unique);
            return unique;
        }

        public static string ConvertTextOrData(string source, string format, string outputFolder)
        {
            Directory.CreateDirectory(outputFolder);
            string srcExt = Path.GetExtension(source).TrimStart('.').ToLowerInvariant();
            string fmt = (format ?? "txt").Trim().ToLowerInvariant();
            string output = UniquePath(Path.Combine(outputFolder, Path.GetFileNameWithoutExtension(source) + "." + fmt));
            string raw = File.ReadAllText(source);
            string result;

            if (fmt == "txt")
            {
                if (srcExt == "json")
                {
                    try
                    {
                        using var doc = System.Text.Json.JsonDocument.Parse(raw);
                        result = System.Text.Json.JsonSerializer.Serialize(doc.RootElement, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                    }
                    catch { result = raw; }
                }
                else if (srcExt == "html" || srcExt == "htm")
                {
                    result = System.Text.RegularExpressions.Regex.Replace(raw, "<[^>]+>", " ");
                    result = System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(result, @"\s+", " ").Trim());
                }
                else
                {
                    result = raw;
                }
            }
            else if (fmt == "json")
            {
                if (srcExt == "csv" || srcExt == "tsv")
                {
                    char sep = srcExt == "tsv" ? '\t' : ',';
                    var lines = raw.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                    var rows = new List<Dictionary<string, string>>();
                    if (lines.Length > 0)
                    {
                        var headers = lines[0].Split(sep).Select(h => h.Trim().Trim('"')).ToArray();
                        for (int i = 1; i < lines.Length; i++)
                        {
                            var cols = lines[i].Split(sep);
                            var obj = new Dictionary<string, string>();
                            for (int c = 0; c < headers.Length; c++)
                                obj[headers[c]] = c < cols.Length ? cols[c].Trim().Trim('"') : "";
                            rows.Add(obj);
                        }
                    }
                    result = System.Text.Json.JsonSerializer.Serialize(rows, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                }
                else if (srcExt == "xml")
                {
                    var xdoc = System.Xml.Linq.XDocument.Parse(raw);
                    object ToObj(System.Xml.Linq.XElement el) => el.HasElements
                        ? el.Elements().GroupBy(e => e.Name.LocalName).ToDictionary(g => g.Key, g => g.Count() == 1 ? ToObj(g.First()) : (object)g.Select(ToObj).ToList())
                        : (object)el.Value;
                    result = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object> { [xdoc.Root.Name.LocalName] = ToObj(xdoc.Root) },
                        new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                }
                else
                {
                    var lines = raw.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
                    result = System.Text.Json.JsonSerializer.Serialize(new { text = raw, lines }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                }
            }
            else if (fmt == "csv" || fmt == "tsv")
            {
                string sep = fmt == "tsv" ? "\t" : ",";
                if (srcExt == "csv" || srcExt == "tsv")
                {
                    char oldSep = srcExt == "tsv" ? '\t' : ',';
                    result = string.Join(Environment.NewLine, raw.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None).Select(l => string.Join(sep, l.Split(oldSep))));
                }
                else if (srcExt == "json")
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(raw);
                    var sb = new System.Text.StringBuilder();
                    if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0 && doc.RootElement[0].ValueKind == System.Text.Json.JsonValueKind.Object)
                    {
                        var keys = doc.RootElement[0].EnumerateObject().Select(p => p.Name).ToList();
                        sb.AppendLine(string.Join(sep, keys));
                        foreach (var item in doc.RootElement.EnumerateArray())
                            sb.AppendLine(string.Join(sep, keys.Select(k => item.TryGetProperty(k, out var v) ? v.ToString().Replace(sep, " ") : "")));
                    }
                    else sb.Append(raw);
                    result = sb.ToString();
                }
                else
                {
                    result = string.Join(Environment.NewLine, raw.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None));
                }
            }
            else if (fmt == "xml")
            {
                var root = new System.Xml.Linq.XElement("root", new System.Xml.Linq.XElement("content", raw));
                result = new System.Xml.Linq.XDocument(root).ToString();
            }
            else if (fmt == "yaml")
            {
                if (srcExt == "json")
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(raw);
                    var sb = new System.Text.StringBuilder();
                    void WriteYaml(System.Text.Json.JsonElement el, int indent)
                    {
                        string pad = new string(' ', indent);
                        if (el.ValueKind == System.Text.Json.JsonValueKind.Object)
                        {
                            foreach (var p in el.EnumerateObject())
                            {
                                if (p.Value.ValueKind == System.Text.Json.JsonValueKind.Object || p.Value.ValueKind == System.Text.Json.JsonValueKind.Array)
                                { sb.AppendLine($"{pad}{p.Name}:"); WriteYaml(p.Value, indent + 2); }
                                else sb.AppendLine($"{pad}{p.Name}: {p.Value}");
                            }
                        }
                        else if (el.ValueKind == System.Text.Json.JsonValueKind.Array)
                        {
                            foreach (var item in el.EnumerateArray())
                            {
                                if (item.ValueKind == System.Text.Json.JsonValueKind.Object || item.ValueKind == System.Text.Json.JsonValueKind.Array)
                                { sb.AppendLine($"{pad}-"); WriteYaml(item, indent + 2); }
                                else sb.AppendLine($"{pad}- {item}");
                            }
                        }
                        else sb.AppendLine($"{pad}{el}");
                    }
                    WriteYaml(doc.RootElement, 0);
                    result = sb.ToString();
                }
                else result = raw;
            }
            else if (fmt == "html")
            {
                string esc = System.Net.WebUtility.HtmlEncode(raw).Replace("\n", "<br/>\n");
                result = $"<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>{System.Net.WebUtility.HtmlEncode(Path.GetFileNameWithoutExtension(source))}</title></head><body><pre>{esc}</pre></body></html>";
            }
            else // md
            {
                result = srcExt == "html" || srcExt == "htm"
                    ? System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(raw, "<[^>]+>", ""))
                    : raw;
            }

            File.WriteAllText(output, result);
            return output;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassNameW(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowExW(IntPtr parent, IntPtr childAfter, string className, string windowTitle);

        // Reliably reads the currently selected file from Windows 11 Tabbed File Explorer,
        // classic File Explorer, or the Windows Desktop via Shell.Application IShellWindows COM.
        public static string TryGetExplorerSelectedFile()
        {
            string[] all = TryGetExplorerSelectedFiles();
            return all.Length > 0 ? all[0] : "";
        }

        public static string[] TryGetExplorerSelectedFiles()
        {
            try
            {
                IntPtr fg = GetForegroundWindow();
                IntPtr fgRoot = fg != IntPtr.Zero ? GetAncestor(fg, 2 /* GA_ROOT */) : IntPtr.Zero;
                var clsBuf = new System.Text.StringBuilder(64);
                if (fgRoot != IntPtr.Zero) GetClassNameW(fgRoot, clsBuf, clsBuf.Capacity);
                string fgClass = clsBuf.ToString();

                Type shellType = Type.GetTypeFromProgID("Shell.Application");
                if (shellType == null) return Array.Empty<string>();
                dynamic shell = Activator.CreateInstance(shellType);
                if (shell == null) return Array.Empty<string>();
                try
                {
                    dynamic windows = shell.Windows();
                    static string[] ReadSelection(dynamic sel)
                    {
                        if (sel == null) return Array.Empty<string>();
                        int c = (int)sel.Count;
                        if (c <= 0) return Array.Empty<string>();
                        var list = new List<string>(c);
                        for (int k = 0; k < c; k++)
                        {
                            try
                            {
                                string p = (string)sel.Item(k).Path;
                                if (!string.IsNullOrWhiteSpace(p) && File.Exists(p)) list.Add(p);
                            }
                            catch { }
                        }
                        return list.ToArray();
                    }

                    // Tier 1: Desktop selection (Progman / WorkerW)
                    if (fgClass.Equals("Progman", StringComparison.OrdinalIgnoreCase) ||
                        fgClass.Equals("WorkerW", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            object empty = 0;
                            int dummy = 0;
                            dynamic desktopWin = windows.FindWindowSW(ref empty, ref empty, 8 /* SWC_DESKTOP */, out dummy, 1 /* SWFO_NEEDDISPATCH */);
                            if (desktopWin != null)
                            {
                                var dPaths = ReadSelection(desktopWin.Document?.SelectedItems());
                                if (dPaths.Length > 0) return dPaths;
                            }
                        }
                        catch { }
                    }

                    // Tier 2: Match active Explorer window (including Windows 11 multi-tab windows)
                    string[] sameWindowMatch = Array.Empty<string>();
                    string[] anyExplorerFallback = Array.Empty<string>();
                    int count = (int)windows.Count;
                    for (int i = 0; i < count; i++)
                    {
                        try
                        {
                            dynamic win = windows.Item(i);
                            if (win == null) continue;
                            IntPtr hwnd = new IntPtr((long)win.HWND);
                            dynamic doc = win.Document;
                            if (doc == null) continue;
                            var paths = ReadSelection(doc.SelectedItems());
                            if (paths.Length == 0) continue;

                            if (hwnd == fg || hwnd == fgRoot)
                                sameWindowMatch = paths;
                            else if (anyExplorerFallback.Length == 0)
                                anyExplorerFallback = paths;
                        }
                        catch { }
                    }
                    if (sameWindowMatch.Length > 0) return sameWindowMatch;
                    return anyExplorerFallback;
                }
                finally
                {
                    try { Marshal.ReleaseComObject(shell); } catch { }
                }
            }
            catch { return Array.Empty<string>(); }
        }

        public static void Start(GlobalAppState state)
        {
            if (state == null || state.Conversion.Busy) return;
            string source = state.Conversion.SourcePath;
            if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
            {
                state.Conversion.Error = "Choose a file first.";
                WindowsSystemHooks.RequestUiWake();
                return;
            }

            string format = state.Conversion.TargetFormat;
            string folder = DefaultOutputFolder(state);
            int quality = Math.Clamp(state.Settings.FileConversionQuality, 1, 100);
            int maxDim = Math.Max(0, state.Settings.FileConversionMaxDimension);

            state.Conversion.Busy = true;
            state.Conversion.Error = "";
            state.Conversion.LastOutputPath = "";
            state.Conversion.ProgressPercent = -1;
            state.Conversion.Status = "Converting " + Path.GetFileName(source) + "…";
            WindowsSystemHooks.RequestUiWake();

            _ = Task.Run(async () =>
            {
                try
                {
                    string output;
                    if (Path.GetExtension(source).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                    {
                        output = await ConvertPdfAsync(state, source, format, folder, quality, maxDim).ConfigureAwait(false);
                    }
                    else
                    {
                        output = ConvertImage(source, format, folder, quality, maxDim);
                    }
                    lock (state.SyncRoot)
                    {
                        state.Conversion.Busy = false;
                        state.Conversion.ProgressPercent = 100;
                        state.Conversion.Status = "Done.";
                        state.Conversion.LastOutputPath = output;
                    }
                }
                catch (Exception ex)
                {
                    lock (state.SyncRoot)
                    {
                        state.Conversion.Busy = false;
                        state.Conversion.ProgressPercent = -1;
                        state.Conversion.Status = "";
                        state.Conversion.Error = ex.Message;
                    }
                }
                WindowsSystemHooks.RequestUiWake();
            });
        }

        public static string ConvertImage(string source, string format, string outputFolder, int quality, int maxDimension)
        {
            Directory.CreateDirectory(outputFolder);
            string normalized = NormalizeForGdi(source);
            try
            {
                using var original = new Bitmap(normalized);
                int width = original.Width, height = original.Height;
                if (maxDimension > 0 && Math.Max(width, height) > maxDimension)
                {
                    double scale = maxDimension / (double)Math.Max(width, height);
                    width = Math.Max(1, (int)Math.Round(width * scale));
                    height = Math.Max(1, (int)Math.Round(height * scale));
                }
                using var resized = new Bitmap(width, height, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(resized))
                {
                    g.CompositingQuality = System.Drawing.Drawing2D.CompositingQuality.HighQuality;
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                    g.DrawImage(original, 0, 0, width, height);
                }

                string ext = format.ToLowerInvariant() switch
                {
                    "jpg" => ".jpg",
                    "jpeg" => ".jpeg",
                    "ico" => ".ico",
                    "webp" => ".webp",
                    "bmp" => ".bmp",
                    "gif" => ".gif",
                    _ => ".png"
                };
                string output = UniquePath(Path.Combine(outputFolder,
                    Path.GetFileNameWithoutExtension(source) + ext));

                if (ext == ".ico")
                {
                    SaveIco(resized, output);
                    return output;
                }

                if (ext == ".webp")
                {
                    string tempPng = Path.Combine(Path.GetTempPath(), "openpixel-convert-" + Guid.NewGuid().ToString("N") + ".png");
                    resized.Save(tempPng, ImageFormat.Png);
                    try
                    {
                        using var input = File.OpenRead(tempPng);
                        using var bitmap = SKBitmap.Decode(input);
                        if (bitmap == null) throw new InvalidOperationException("This image could not be decoded.");
                        using var image = SKImage.FromBitmap(bitmap);
                        using var data = image.Encode(SKEncodedImageFormat.Webp, Math.Clamp(quality, 1, 100));
                        using var fs = File.Create(output);
                        data.SaveTo(fs);
                    }
                    finally
                    {
                        try { File.Delete(tempPng); } catch { }
                    }
                    return output;
                }

                if (ext == ".jpg" || ext == ".jpeg")
                {
                    using var flattened = new Bitmap(width, height, PixelFormat.Format24bppRgb);
                    using (var g = Graphics.FromImage(flattened))
                    {
                        g.Clear(Color.White);
                        g.DrawImage(resized, 0, 0, width, height);
                    }
                    SaveJpeg(flattened, output, quality);
                }
                else if (ext == ".bmp") resized.Save(output, ImageFormat.Bmp);
                else if (ext == ".gif") resized.Save(output, ImageFormat.Gif);
                else resized.Save(output, ImageFormat.Png);
                return output;
            }
            finally
            {
                if (!string.Equals(normalized, source, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(normalized); } catch { }
                }
            }
        }

        private static void SaveIco(Bitmap source, string path)
        {
            int size = Math.Min(256, Math.Max(source.Width, source.Height));
            using var iconBmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(iconBmp))
            {
                g.Clear(Color.Transparent);
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                float scale = Math.Min((float)size / source.Width, (float)size / source.Height);
                int dw = Math.Max(1, (int)Math.Round(source.Width * scale));
                int dh = Math.Max(1, (int)Math.Round(source.Height * scale));
                g.DrawImage(source, (size - dw) / 2, (size - dh) / 2, dw, dh);
            }
            using var pngMs = new MemoryStream();
            iconBmp.Save(pngMs, ImageFormat.Png);
            byte[] pngBytes = pngMs.ToArray();

            // Write standard 1-entry Windows ICO header with PNG payload (Vista+ native format)
            using var fs = File.Create(path);
            using var bw = new BinaryWriter(fs);
            bw.Write((ushort)0); // reserved
            bw.Write((ushort)1); // type = ICO
            bw.Write((ushort)1); // image count
            bw.Write((byte)(size >= 256 ? 0 : size)); // width (0 = 256)
            bw.Write((byte)(size >= 256 ? 0 : size)); // height (0 = 256)
            bw.Write((byte)0);   // color palette
            bw.Write((byte)0);   // reserved
            bw.Write((ushort)1); // color planes
            bw.Write((ushort)32);// bits per pixel
            bw.Write((uint)pngBytes.Length); // image data size
            bw.Write((uint)22);  // offset (6 header + 16 entry)
            bw.Write(pngBytes);
        }

        public static async Task<string> ConvertPdfAsync(
            GlobalAppState state, string source, string format, string outputFolder, int quality, int maxDimension)
        {
            StorageFile file = await StorageFile.GetFileFromPathAsync(source);
            PdfDocument document = await PdfDocument.LoadFromFileAsync(file);
            string baseName = Path.GetFileNameWithoutExtension(source);
            string folder = Path.Combine(outputFolder, baseName + " pages");
            Directory.CreateDirectory(folder);

            int count = (int)document.PageCount;
            for (uint i = 0; i < document.PageCount; i++)
            {
                using PdfPage page = document.GetPage(i);
                using var ras = new InMemoryRandomAccessStream();
                var options = new PdfPageRenderOptions();
                if (maxDimension > 0)
                {
                    double longest = Math.Max(page.Size.Width, page.Size.Height);
                    if (longest > maxDimension)
                    {
                        double scale = maxDimension / longest;
                        options.DestinationWidth = (uint)Math.Max(1, page.Size.Width * scale);
                        options.DestinationHeight = (uint)Math.Max(1, page.Size.Height * scale);
                    }
                }
                await page.RenderToStreamAsync(ras, options);
                using Stream net = ras.AsStreamForRead();
                using var ms = new MemoryStream();
                await net.CopyToAsync(ms);
                ms.Position = 0;
                using var bitmap = new Bitmap(ms);
                string ext = format.Equals("JPG", StringComparison.OrdinalIgnoreCase) ? ".jpg" : ".png";
                string path = Path.Combine(folder, "page-" + (i + 1).ToString("00") + ext);
                if (ext == ".jpg") SaveJpeg(bitmap, path, quality);
                else bitmap.Save(path, ImageFormat.Png);

                if (state != null)
                {
                    lock (state.SyncRoot)
                    {
                        state.Conversion.ProgressPercent = count == 0 ? 100 : (int)((i + 1) * 100 / count);
                        state.Conversion.Status = $"Page {i + 1} of {count}…";
                    }
                    WindowsSystemHooks.RequestUiWake();
                }
            }
            return folder;
        }

        private static string NormalizeForGdi(string path)
        {
            string ext = Path.GetExtension(path);
            if (!ext.Equals(".webp", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".heic", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".heif", StringComparison.OrdinalIgnoreCase))
                return path;

            string temp = Path.Combine(Path.GetTempPath(), "meniq-src-" + Guid.NewGuid().ToString("N") + ".png");
            using (var input = File.OpenRead(path))
            using (var bitmap = SKBitmap.Decode(input))
            {
                if (bitmap != null)
                {
                    using var image = SKImage.FromBitmap(bitmap);
                    using var data = image.Encode(SKEncodedImageFormat.Png, 100);
                    using var fs = File.Create(temp);
                    data.SaveTo(fs);
                    return temp;
                }
            }

            // Fallback to Windows Imaging Component (WIC) for HEIC/HEIF
            try
            {
                using var fileStream = File.OpenRead(path);
                using var ras = fileStream.AsRandomAccessStream();
                var decoder = Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(ras).GetAwaiter().GetResult();
                using var outStream = File.Create(temp);
                using var outRas = outStream.AsRandomAccessStream();
                var encoder = Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, outRas).GetAwaiter().GetResult();
                var pixelProvider = decoder.GetPixelDataAsync(
                    Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
                    Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
                    new Windows.Graphics.Imaging.BitmapTransform(),
                    Windows.Graphics.Imaging.ExifOrientationMode.RespectExifOrientation,
                    Windows.Graphics.Imaging.ColorManagementMode.ColorManageToSRgb).GetAwaiter().GetResult();
                encoder.SetPixelData(
                    Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
                    Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
                    decoder.PixelWidth,
                    decoder.PixelHeight,
                    decoder.DpiX,
                    decoder.DpiY,
                    pixelProvider.DetachPixelData());
                encoder.FlushAsync().GetAwaiter().GetResult();
                return temp;
            }
            catch
            {
                throw new InvalidOperationException($"This {ext.ToUpperInvariant()} image could not be decoded.");
            }
        }

        private static void SaveJpeg(Bitmap bitmap, string path, int quality)
        {
            ImageCodecInfo encoder = ImageCodecInfo.GetImageEncoders()
                .FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
            if (encoder == null)
            {
                bitmap.Save(path, ImageFormat.Jpeg);
                return;
            }
            using var parameters = new EncoderParameters(1);
            parameters.Param[0] = new EncoderParameter(Encoder.Quality, (long)Math.Clamp(quality, 1, 100));
            bitmap.Save(path, encoder, parameters);
        }

        private static string UniquePath(string path)
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return path;
            string folder = Path.GetDirectoryName(path) ?? "";
            string name = Path.GetFileNameWithoutExtension(path);
            string ext = Path.GetExtension(path);
            for (int i = 1; i < 1000; i++)
            {
                string candidate = Path.Combine(folder, name + "-" + i + ext);
                if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
            }
            return Path.Combine(folder, name + "-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ext);
        }
    }
}
