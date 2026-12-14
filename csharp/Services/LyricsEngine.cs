using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using OpenPixel.Core;

namespace OpenPixel.Services
{
    public sealed class LyricsSearchResult
    {
        public string ProviderName { get; set; } = "";
        public List<LyricLine> Lines { get; set; } = new();
        public bool HasTranslation { get; set; }
        public bool HasRomanization { get; set; }
    }

    // ========================================================================
    // Multi-Format Synced Lyrics Parser
    // Supports:
    //   - TTML word/syllable-synced (<p begin/end><span begin/end>, x-translation, x-roman, x-bg)
    //   - Enhanced LRC (<mm:ss.xx>word and [mm:ss.xx]word)
    //   - Netease YRC word-by-word ([startMs,durMs](charStartMs,charDurMs,0)word)
    //   - QRC / KRC syllable lines ([startMs,durMs]word(offsetMs,durMs))
    //   - Standard LRC multi-track & plain text lyrics
    // ========================================================================
    public static class LyricsParser
    {
        private static readonly XNamespace Ttm = "http://www.ns.ttml#metadata";
        private static readonly XNamespace TtmW3 = "http://www.w3.org/ns/ttml#metadata";
        private static readonly XNamespace Tts = "http://www.w3.org/ns/ttml#styling";
        private static readonly XNamespace Amll = "http://www.example.com/ns/amll";
        private static readonly XNamespace Itunes = "http://music.apple.com/lyric-ttml-internal";
        private static readonly XNamespace LegacyItunes = "http://itunes.apple.com/lyric-ttml-extensions";

        private static readonly Regex LrcTagRegex = new(@"\[(\d{1,3}):(\d{2})(?:[\.:](\d{1,3}))?\]", RegexOptions.Compiled);
        private static readonly Regex EnhancedSyllableRegex = new(@"([\[<])(\d{1,3}):(\d{2})(?:[\.:](\d{1,3}))?([\]>])([^\[\]<>]*)", RegexOptions.Compiled);
        private static readonly Regex YrcLineHeaderRegex = new(@"^\[(\d+),(\d+)\](.*)$", RegexOptions.Compiled);
        private static readonly Regex YrcWordRegex = new(@"\((\d+),(\d+),\d+\)([^\(]*)", RegexOptions.Compiled);
        private static readonly Regex QrcWordRegex = new(@"([^\(\r\n]+)\((\d+),(\d+)\)", RegexOptions.Compiled);

        public static List<LyricLine> ParseAuto(string raw, string translationRaw = null, string romanRaw = null)
        {
            if (string.IsNullOrWhiteSpace(raw)) return new List<LyricLine>();
            string trimmed = raw.TrimStart();

            List<LyricLine> lines;
            if (trimmed.StartsWith("<tt", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase))
            {
                lines = ParseTtml(raw);
            }
            else if (LooksLikeYrc(raw))
            {
                lines = ParseYrc(raw);
            }
            else if (LooksLikeQrc(raw))
            {
                lines = ParseQrc(raw);
            }
            else
            {
                lines = ParseLrcOrEnhanced(raw);
            }

            if (lines.Count == 0 && !trimmed.StartsWith("<", StringComparison.Ordinal))
            {
                lines = ParsePlain(raw);
            }

            if (lines.Count > 0)
            {
                if (!string.IsNullOrWhiteSpace(translationRaw))
                    AttachAuxTrack(lines, ParseLrcOrEnhanced(translationRaw), isRoman: false);
                if (!string.IsNullOrWhiteSpace(romanRaw))
                    AttachAuxTrack(lines, ParseLrcOrEnhanced(romanRaw), isRoman: true);
                FinalizeEndTimes(lines);
            }
            return lines;
        }

        private static bool LooksLikeYrc(string raw)
        {
            foreach (string l in raw.Split('\n', 20))
            {
                string s = l.Trim();
                if (s.Length > 8 && s[0] == '[' && char.IsDigit(s[1]) && YrcLineHeaderRegex.IsMatch(s) && YrcWordRegex.IsMatch(s))
                    return true;
            }
            return false;
        }

        private static bool LooksLikeQrc(string raw)
        {
            foreach (string l in raw.Split('\n', 20))
            {
                string s = l.Trim();
                if (s.Length > 8 && s[0] == '[' && char.IsDigit(s[1]) && YrcLineHeaderRegex.IsMatch(s) && QrcWordRegex.IsMatch(s))
                    return true;
            }
            return false;
        }

        public static List<LyricLine> ParseTtml(string xmlContent)
        {
            var result = new List<LyricLine>();
            if (string.IsNullOrWhiteSpace(xmlContent)) return result;
            try
            {
                using var sr = new StringReader(xmlContent);
                using var xr = XmlReader.Create(sr, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                XElement root = XDocument.Load(xr, LoadOptions.PreserveWhitespace).Root;
                if (root == null || root.Name.LocalName != "tt") return result;

                var auxTrans = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var auxRoman = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                ReadTtmlHeadAux(root, auxTrans, auxRoman);

                foreach (XElement body in root.Elements().Where(e => e.Name.LocalName == "body"))
                {
                    foreach (XElement p in body.Descendants().Where(e => e.Name.LocalName == "p"))
                    {
                        double? start = ParseTtmlTime(p.Attribute("begin")?.Value);
                        double? end = ParseTtmlTime(p.Attribute("end")?.Value);
                        if (!start.HasValue) continue;

                        string key = (string)p.Attribute(Itunes + "key") ?? (string)p.Attribute(LegacyItunes + "key") ?? "";
                        string agent = (string)p.Attribute(TtmW3 + "agent") ?? (string)p.Attribute(Ttm + "agent") ?? "";

                        var mainLine = ReadTtmlVocal(p, start.Value, end ?? (start.Value + 4.0), agent, false, out LyricLine bgLine);
                        if (!string.IsNullOrEmpty(key))
                        {
                            if (auxTrans.TryGetValue(key, out string tr) && string.IsNullOrWhiteSpace(mainLine.Translation))
                                mainLine.Translation = tr;
                            if (auxRoman.TryGetValue(key, out string rm) && string.IsNullOrWhiteSpace(mainLine.Romanization))
                                mainLine.Romanization = rm;
                        }
                        if (!string.IsNullOrWhiteSpace(mainLine.Text))
                            result.Add(mainLine);
                        if (bgLine != null && !string.IsNullOrWhiteSpace(bgLine.Text))
                            result.Add(bgLine);
                    }
                }
                result.Sort((a, b) => a.TimestampSec.CompareTo(b.TimestampSec));
                FinalizeEndTimes(result);
            }
            catch { }
            return result;
        }

        private static void ReadTtmlHeadAux(XElement root, Dictionary<string, string> trans, Dictionary<string, string> roman)
        {
            foreach (XElement item in root.Descendants().Where(e => e.Name.LocalName == "text" || e.Name.LocalName == "translation" || e.Name.LocalName == "transliteration"))
            {
                string key = (string)item.Attribute("for");
                if (string.IsNullOrWhiteSpace(key)) continue;
                string txt = item.Value.Trim();
                if (string.IsNullOrWhiteSpace(txt)) continue;
                string parentName = item.Parent?.Name.LocalName ?? "";
                if (parentName.Contains("translit", StringComparison.OrdinalIgnoreCase) || item.Name.LocalName == "transliteration")
                    roman[key] = txt;
                else
                    trans[key] = txt;
            }
        }

        private static LyricLine ReadTtmlVocal(XElement element, double lineStart, double lineEnd, string agent, bool isBg, out LyricLine bgLine)
        {
            bgLine = null;
            var syllables = new List<LyricSyllable>();
            var sb = new StringBuilder();
            var transSb = new StringBuilder();
            var romanSb = new StringBuilder();

            foreach (XNode node in element.Nodes())
            {
                if (node is XText xt)
                {
                    string v = xt.Value.Replace('\r', ' ').Replace('\n', ' ');
                    if (!string.IsNullOrEmpty(v) && v.All(char.IsWhiteSpace) && syllables.Count > 0 && !syllables[^1].Text.EndsWith(' '))
                    {
                        syllables[^1].Text += " ";
                        sb.Append(' ');
                    }
                    else if (!string.IsNullOrWhiteSpace(v) && element.Elements().All(c => c.Name.LocalName != "span" || !IsContentSpan(c)))
                    {
                        sb.Append(v);
                    }
                }
                else if (node is XElement span && span.Name.LocalName == "span")
                {
                    string role = (string)span.Attribute(TtmW3 + "role") ?? (string)span.Attribute(Ttm + "role") ?? "";
                    if (role == "x-translation")
                    {
                        if (transSb.Length > 0) transSb.Append(' ');
                        transSb.Append(span.Value.Trim());
                    }
                    else if (role == "x-roman")
                    {
                        if (romanSb.Length > 0) romanSb.Append(' ');
                        romanSb.Append(span.Value.Trim());
                    }
                    else if (role == "x-bg" && !isBg)
                    {
                        double bStart = ParseTtmlTime(span.Attribute("begin")?.Value) ?? lineStart;
                        double bEnd = ParseTtmlTime(span.Attribute("end")?.Value) ?? lineEnd;
                        bgLine = ReadTtmlVocal(span, bStart, bEnd, agent, true, out _);
                    }
                    else
                    {
                        string wordText = ReadSpanBaseText(span);
                        if (string.IsNullOrEmpty(wordText)) continue;
                        double? wStart = ParseTtmlTime(span.Attribute("begin")?.Value);
                        double? wEnd = ParseTtmlTime(span.Attribute("end")?.Value);
                        if (wStart.HasValue)
                        {
                            double ws = wStart.Value;
                            double we = wEnd ?? (ws + 0.35);
                            syllables.Add(new LyricSyllable
                            {
                                StartSec = ws,
                                EndSec = Math.Max(ws + 0.04, we),
                                Text = wordText,
                                StartIndex = sb.Length
                            });
                        }
                        sb.Append(wordText);
                    }
                }
            }

            string cleanText = sb.ToString().Trim();
            if (isBg && cleanText.Length >= 2 && (cleanText[0] == '(' || cleanText[0] == '\uFF08') && (cleanText[^1] == ')' || cleanText[^1] == '\uFF09'))
                cleanText = cleanText[1..^1].Trim();

            return new LyricLine
            {
                TimestampSec = lineStart,
                EndSec = Math.Max(lineStart + 0.25, lineEnd),
                Text = cleanText,
                Translation = transSb.ToString().Trim(),
                Romanization = romanSb.ToString().Trim(),
                HasRealSyllables = syllables.Count > 1,
                IsBackgroundVocal = isBg,
                AgentId = agent,
                Syllables = syllables
            };
        }

        private static bool IsContentSpan(XElement span)
        {
            string role = (string)span.Attribute(TtmW3 + "role") ?? (string)span.Attribute(Ttm + "role") ?? "";
            return role != "x-translation" && role != "x-roman" && role != "x-bg";
        }

        private static string ReadSpanBaseText(XElement span)
        {
            if ((string)span.Attribute(Tts + "ruby") == "container")
            {
                return span.Elements().LastOrDefault(e => (string)e.Attribute(Tts + "ruby") == "base")?.Value ?? "";
            }
            return span.Value;
        }

        public static double? ParseTtmlTime(string val)
        {
            if (string.IsNullOrWhiteSpace(val)) return null;
            string s = val.Trim();
            if (s.EndsWith("s", StringComparison.OrdinalIgnoreCase) &&
                double.TryParse(s[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out double secOnly))
                return secOnly;

            string[] parts = s.Split(':');
            double total = 0.0;
            for (int i = 0; i < parts.Length; ++i)
            {
                if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double p))
                    return null;
                total = total * 60.0 + p;
            }
            return total;
        }

        public static List<LyricLine> ParseYrc(string raw)
        {
            var list = new List<LyricLine>();
            foreach (string rawLine in raw.Split('\n'))
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line)) continue;
                Match hm = YrcLineHeaderRegex.Match(line);
                if (!hm.Success) continue;
                if (!long.TryParse(hm.Groups[1].Value, out long startMs) || !long.TryParse(hm.Groups[2].Value, out long durMs)) continue;
                string body = hm.Groups[3].Value;
                var matches = YrcWordRegex.Matches(body);
                var syllables = new List<LyricSyllable>();
                var sb = new StringBuilder();
                foreach (Match wm in matches)
                {
                    if (!long.TryParse(wm.Groups[1].Value, out long wStartMs) || !long.TryParse(wm.Groups[2].Value, out long wDurMs)) continue;
                    string txt = wm.Groups[3].Value;
                    if (string.IsNullOrEmpty(txt)) continue;
                    syllables.Add(new LyricSyllable
                    {
                        StartSec = wStartMs / 1000.0,
                        EndSec = (wStartMs + Math.Max(40, wDurMs)) / 1000.0,
                        Text = txt,
                        StartIndex = sb.Length
                    });
                    sb.Append(txt);
                }
                string full = sb.ToString().Trim();
                if (string.IsNullOrWhiteSpace(full)) continue;
                list.Add(new LyricLine
                {
                    TimestampSec = startMs / 1000.0,
                    EndSec = (startMs + Math.Max(250, durMs)) / 1000.0,
                    Text = full,
                    HasRealSyllables = syllables.Count > 1,
                    Syllables = syllables
                });
            }
            list.Sort((a, b) => a.TimestampSec.CompareTo(b.TimestampSec));
            FinalizeEndTimes(list);
            return list;
        }

        public static List<LyricLine> ParseQrc(string raw)
        {
            var list = new List<LyricLine>();
            foreach (string rawLine in raw.Split('\n'))
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line)) continue;
                Match hm = YrcLineHeaderRegex.Match(line);
                if (!hm.Success) continue;
                if (!long.TryParse(hm.Groups[1].Value, out long startMs) || !long.TryParse(hm.Groups[2].Value, out long durMs)) continue;
                var matches = QrcWordRegex.Matches(hm.Groups[3].Value);
                var syllables = new List<LyricSyllable>();
                var sb = new StringBuilder();
                foreach (Match wm in matches)
                {
                    string txt = wm.Groups[1].Value;
                    if (!long.TryParse(wm.Groups[2].Value, out long wStartMs) || !long.TryParse(wm.Groups[3].Value, out long wDurMs)) continue;
                    syllables.Add(new LyricSyllable
                    {
                        StartSec = wStartMs / 1000.0,
                        EndSec = (wStartMs + Math.Max(40, wDurMs)) / 1000.0,
                        Text = txt,
                        StartIndex = sb.Length
                    });
                    sb.Append(txt);
                }
                string full = sb.ToString().Trim();
                if (string.IsNullOrWhiteSpace(full)) continue;
                list.Add(new LyricLine
                {
                    TimestampSec = startMs / 1000.0,
                    EndSec = (startMs + Math.Max(250, durMs)) / 1000.0,
                    Text = full,
                    HasRealSyllables = syllables.Count > 1,
                    Syllables = syllables
                });
            }
            list.Sort((a, b) => a.TimestampSec.CompareTo(b.TimestampSec));
            FinalizeEndTimes(list);
            return list;
        }

        public static List<LyricLine> ParseLrcOrEnhanced(string lrcText)
        {
            var rawItems = new List<LyricLine>();
            if (string.IsNullOrWhiteSpace(lrcText)) return rawItems;

            foreach (string rawLine in lrcText.Split('\n'))
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line)) continue;

                MatchCollection sylMatches = EnhancedSyllableRegex.Matches(line);
                if (sylMatches.Count > 1)
                {
                    var syllables = new List<LyricSyllable>();
                    var sb = new StringBuilder();
                    foreach (Match m in sylMatches)
                    {
                        double sec = ParseTagTime(m.Groups[2].Value, m.Groups[3].Value, m.Groups[4].Value);
                        string txt = m.Groups[6].Value;
                        if (string.IsNullOrEmpty(txt) && syllables.Count == 0)
                        {
                            // Line prefix timestamp before <mm:ss> word tags
                            syllables.Add(new LyricSyllable { StartSec = sec, EndSec = sec + 0.3, Text = "", StartIndex = 0 });
                            continue;
                        }
                        syllables.Add(new LyricSyllable { StartSec = sec, EndSec = sec + 0.35, Text = txt, StartIndex = sb.Length });
                        sb.Append(txt);
                    }
                    syllables.RemoveAll(s => string.IsNullOrEmpty(s.Text));
                    for (int k = 0; k + 1 < syllables.Count; ++k)
                        syllables[k].EndSec = Math.Max(syllables[k].StartSec + 0.05, syllables[k + 1].StartSec);

                    string joined = sb.ToString().Trim();
                    if (!string.IsNullOrWhiteSpace(joined) && syllables.Count > 0)
                    {
                        rawItems.Add(new LyricLine
                        {
                            TimestampSec = syllables[0].StartSec,
                            EndSec = syllables[^1].EndSec,
                            Text = joined,
                            HasRealSyllables = syllables.Count > 1,
                            Syllables = syllables
                        });
                        continue;
                    }
                }

                var tags = LrcTagRegex.Matches(line);
                if (tags.Count == 0) continue;
                string lyricText = LrcTagRegex.Replace(line, "").Trim();
                if (lyricText == "//") lyricText = "";
                if (string.IsNullOrEmpty(lyricText)) lyricText = "\u266A";

                foreach (Match m in tags)
                {
                    double ts = ParseTagTime(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Success ? m.Groups[3].Value : "");
                    rawItems.Add(new LyricLine { TimestampSec = ts, Text = lyricText });
                }
            }

            // Collapse duplicate same-timestamp entries (primary + translation row inside single .lrc)
            rawItems.Sort((a, b) => a.TimestampSec.CompareTo(b.TimestampSec));
            var merged = new List<LyricLine>(rawItems.Count);
            foreach (var item in rawItems)
            {
                if (merged.Count > 0 && Math.Abs(merged[^1].TimestampSec - item.TimestampSec) < 0.03)
                {
                    if (string.IsNullOrEmpty(merged[^1].Translation) && !string.Equals(merged[^1].Text, item.Text, StringComparison.Ordinal))
                        merged[^1].Translation = item.Text;
                    continue;
                }
                merged.Add(item);
            }
            FinalizeEndTimes(merged);
            return merged;
        }

        private static List<LyricLine> ParsePlain(string plainText)
        {
            var list = new List<LyricLine>();
            if (string.IsNullOrWhiteSpace(plainText)) return list;
            foreach (string rawLine in plainText.Split('\n'))
            {
                string line = rawLine.Trim();
                if (!string.IsNullOrEmpty(line))
                    list.Add(new LyricLine { TimestampSec = -1.0, Text = line });
            }
            return list;
        }

        private static double ParseTagTime(string minS, string secS, string fracS)
        {
            int.TryParse(minS, NumberStyles.Integer, CultureInfo.InvariantCulture, out int min);
            int.TryParse(secS, NumberStyles.Integer, CultureInfo.InvariantCulture, out int sec);
            double frac = 0.0;
            if (!string.IsNullOrEmpty(fracS) && double.TryParse(fracS, NumberStyles.Integer, CultureInfo.InvariantCulture, out double fVal))
                frac = fVal / Math.Pow(10.0, fracS.Length);
            return min * 60.0 + sec + frac;
        }

        private static void AttachAuxTrack(List<LyricLine> main, List<LyricLine> aux, bool isRoman)
        {
            if (main == null || aux == null || aux.Count == 0) return;
            foreach (var line in main)
            {
                LyricLine match = aux.FirstOrDefault(a => Math.Abs(a.TimestampSec - line.TimestampSec) <= 0.35);
                if (match == null || string.IsNullOrWhiteSpace(match.Text) || match.Text == "\u266A") continue;
                if (isRoman) line.Romanization = match.Text;
                else if (string.IsNullOrEmpty(line.Translation)) line.Translation = match.Text;
            }
        }

        public static void FinalizeEndTimes(List<LyricLine> lines)
        {
            for (int i = 0; i < lines.Count; ++i)
            {
                LyricLine cur = lines[i];
                if (cur.TimestampSec < 0) continue;
                double nextTs = i + 1 < lines.Count && lines[i + 1].TimestampSec > cur.TimestampSec
                    ? lines[i + 1].TimestampSec
                    : cur.TimestampSec + 4.2;
                if (cur.EndSec <= cur.TimestampSec + 0.05)
                    cur.EndSec = Math.Max(cur.TimestampSec + 0.4, nextTs);
                if (cur.Syllables.Count > 0)
                {
                    for (int s = 0; s + 1 < cur.Syllables.Count; ++s)
                    {
                        if (cur.Syllables[s].EndSec <= cur.Syllables[s].StartSec)
                            cur.Syllables[s].EndSec = Math.Max(cur.Syllables[s].StartSec + 0.04, cur.Syllables[s + 1].StartSec);
                    }
                    var last = cur.Syllables[^1];
                    if (last.EndSec <= last.StartSec)
                        last.EndSec = Math.Max(last.StartSec + 0.12, cur.EndSec);
                }
            }
        }
    }

    // ========================================================================
    // Prioritized Multi-Source Lyrics Search & Persistent Disk Cache
    // Pipeline: Local Sidecars (.ttml/.elrc/.lrc) -> Disk Cache -> AMLL TTML DB
    //           -> LRCLIB (/get + /search) -> Netease (YRC/LRC) -> Kugou (LRC)
    // ========================================================================
    public static class LyricsSearchManager
    {
        private static readonly HttpClient Http = CreateHttpClient();
        private static readonly string CacheDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OpenPixel", "LyricsCache");

        private static readonly object AmllIndexLock = new();
        private static readonly List<AmllIndexEntry> AmllIndex = new();
        private static bool _amllIndexLoaded;

        private sealed class AmllIndexEntry
        {
            public string RawFile = "";
            public string[] Titles = Array.Empty<string>();
            public string[] Artists = Array.Empty<string>();
            public string[] Albums = Array.Empty<string>();
        }

        private sealed class CachedLyricsDiskDto
        {
            public string ProviderName { get; set; } = "";
            public long SavedUnixSec { get; set; }
            public bool HasTranslation { get; set; }
            public bool HasRomanization { get; set; }
            public List<LyricLine> Lines { get; set; } = new();
        }

        private static HttpClient CreateHttpClient()
        {
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };
            var c = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8) };
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "OpenPixel-Ultimate/2.0");
            return c;
        }

        public static async Task<LyricsSearchResult> FetchBestLyricsAsync(
            GlobalAppState state, string title, string artist, string album, double durationSec, bool forceRefresh, CancellationToken ct)
        {
            string cleanTitle = CleanTitle(title);
            string cleanArtist = CleanArtist(artist);
            if (cleanTitle.Contains(" - ") && (string.IsNullOrWhiteSpace(cleanArtist) ||
                cleanArtist.Contains("VEVO", StringComparison.OrdinalIgnoreCase) ||
                cleanArtist.Contains("Topic", StringComparison.OrdinalIgnoreCase)))
            {
                var parts = cleanTitle.Split(" - ", 2, StringSplitOptions.TrimEntries);
                if (parts.Length == 2 && parts[0].Length > 0 && parts[1].Length > 0)
                {
                    cleanArtist = parts[0];
                    cleanTitle = parts[1];
                }
            }

            if (string.IsNullOrWhiteSpace(cleanTitle))
                return null;

            // 1. Local sidecars always take top priority (.ttml -> .elrc -> .lrc)
            var localRes = TryLoadLocalSidecar(state, cleanTitle, cleanArtist);
            if (localRes != null && localRes.Lines.Count > 0)
                return localRes;

            // 2. Persistent disk cache check
            string cacheKey = BuildCacheKey(cleanTitle, cleanArtist);
            if (!forceRefresh)
            {
                var cached = TryLoadFromDiskCache(cacheKey);
                if (cached != null && cached.Lines.Count > 0)
                    return cached;
            }

            // 3. AMLL TTML DB (authentic word/syllable-level TTML!)
            var amll = await TrySearchAmllTtmlAsync(cleanTitle, cleanArtist, album, ct).ConfigureAwait(false);
            if (amll != null && amll.Lines.Count > 0 && amll.Lines.Any(l => l.TimestampSec >= 0))
            {
                SaveToDiskCache(cacheKey, amll);
                return amll;
            }

            // 4. LRCLIB exact + fuzzy search
            var lrcLib = await TrySearchLrcLibAsync(cleanTitle, cleanArtist, album, durationSec, ct).ConfigureAwait(false);
            if (lrcLib != null && lrcLib.Lines.Count > 0 && lrcLib.Lines.Any(l => l.TimestampSec >= 0))
            {
                SaveToDiskCache(cacheKey, lrcLib);
                return lrcLib;
            }

            // 5. Netease (word-synced YRC + synced LRC + translation + romanization)
            var netease = await TrySearchNeteaseAsync(cleanTitle, cleanArtist, ct).ConfigureAwait(false);
            if (netease != null && netease.Lines.Count > 0 && netease.Lines.Any(l => l.TimestampSec >= 0))
            {
                SaveToDiskCache(cacheKey, netease);
                return netease;
            }

            // 6. Kugou open synced LRC
            var kugou = await TrySearchKugouAsync(cleanTitle, cleanArtist, durationSec, ct).ConfigureAwait(false);
            if (kugou != null && kugou.Lines.Count > 0 && kugou.Lines.Any(l => l.TimestampSec >= 0))
            {
                SaveToDiskCache(cacheKey, kugou);
                return kugou;
            }

            // Fallback to plain LRCLIB lyrics if no synced provider succeeded
            if (lrcLib != null && lrcLib.Lines.Count > 0)
            {
                SaveToDiskCache(cacheKey, lrcLib);
                return lrcLib;
            }
            return null;
        }

        private static LyricsSearchResult TryLoadLocalSidecar(GlobalAppState state, string title, string artist)
        {
            var dirs = new List<string>();
            if (state?.Settings?.LyricsStudio?.LocalLyricsFolders != null)
                dirs.AddRange(state.Settings.LyricsStudio.LocalLyricsFolders);
            try { dirs.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)); } catch { }
            try { dirs.Add(Path.Combine(CacheDir, "Custom")); } catch { }

            string[] exts = { ".ttml", ".elrc", ".lrc" };
            string safeTitle = SanitizeFileName(title);
            string safeArtist = SanitizeFileName(artist);
            var stems = new List<string>();
            if (!string.IsNullOrEmpty(safeArtist))
            {
                stems.Add($"{safeArtist} - {safeTitle}");
                stems.Add($"{safeTitle} - {safeArtist}");
            }
            stems.Add(safeTitle);

            foreach (string dir in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
                foreach (string ext in exts)
                {
                    foreach (string stem in stems)
                    {
                        string path = Path.Combine(dir, stem + ext);
                        if (!File.Exists(path)) continue;
                        try
                        {
                            string raw = File.ReadAllText(path, Encoding.UTF8);
                            var parsed = LyricsParser.ParseAuto(raw);
                            if (parsed.Count > 0)
                            {
                                return new LyricsSearchResult
                                {
                                    ProviderName = "Local " + ext.TrimStart('.').ToUpperInvariant(),
                                    Lines = parsed,
                                    HasTranslation = parsed.Any(l => !string.IsNullOrEmpty(l.Translation)),
                                    HasRomanization = parsed.Any(l => !string.IsNullOrEmpty(l.Romanization))
                                };
                            }
                        }
                        catch { }
                    }
                }
            }
            return null;
        }

        private static async Task<LyricsSearchResult> TrySearchAmllTtmlAsync(string title, string artist, string album, CancellationToken ct)
        {
            try
            {
                await EnsureAmllIndexAsync(ct).ConfigureAwait(false);
                AmllIndexEntry best = null;
                int bestScore = 0;

                lock (AmllIndexLock)
                {
                    foreach (var entry in AmllIndex)
                    {
                        int score = ScoreMetadataMatch(title, artist, album, entry.Titles, entry.Artists, entry.Albums);
                        if (score > bestScore)
                        {
                            bestScore = score;
                            best = entry;
                        }
                    }
                }

                if (best == null || bestScore < 65 || string.IsNullOrWhiteSpace(best.RawFile))
                    return null;

                string url = "https://raw.githubusercontent.com/amll-dev/amll-ttml-db/refs/heads/main/raw-lyrics/" + best.RawFile;
                using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return null;
                string raw = await ReadUtf8Async(resp, ct).ConfigureAwait(false);
                var lines = LyricsParser.ParseTtml(raw);
                if (lines.Count == 0) return null;

                return new LyricsSearchResult
                {
                    ProviderName = "AMLL TTML",
                    Lines = lines,
                    HasTranslation = lines.Any(l => !string.IsNullOrEmpty(l.Translation)),
                    HasRomanization = lines.Any(l => !string.IsNullOrEmpty(l.Romanization))
                };
            }
            catch { return null; }
        }

        private static async Task EnsureAmllIndexAsync(CancellationToken ct)
        {
            string idxPath = Path.Combine(CacheDir, "amll-index.jsonl");
            bool needsDownload = !File.Exists(idxPath) ||
                                 (DateTime.UtcNow - File.GetLastWriteTimeUtc(idxPath)).TotalHours > 24.0;
            if (needsDownload)
            {
                try
                {
                    Directory.CreateDirectory(CacheDir);
                    string url = "https://raw.githubusercontent.com/amll-dev/amll-ttml-db/refs/heads/main/metadata/raw-lyrics-index.jsonl";
                    using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                    if (resp.IsSuccessStatusCode)
                    {
                        string tmp = idxPath + ".tmp";
                        await using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            await resp.Content.CopyToAsync(fs, ct).ConfigureAwait(false);
                        }
                        File.Move(tmp, idxPath, overwrite: true);
                        lock (AmllIndexLock) _amllIndexLoaded = false;
                    }
                }
                catch { }
            }

            if (_amllIndexLoaded || !File.Exists(idxPath)) return;
            var loaded = new List<AmllIndexEntry>(4096);
            try
            {
                foreach (string line in File.ReadLines(idxPath))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (!root.TryGetProperty("metadata", out var metaArr)) continue;
                    if (!root.TryGetProperty("rawLyricFile", out var fileProp)) continue;
                    string rawFile = fileProp.GetString();
                    if (string.IsNullOrWhiteSpace(rawFile)) continue;

                    string[] titles = Array.Empty<string>();
                    string[] artists = Array.Empty<string>();
                    string[] albums = Array.Empty<string>();
                    foreach (var m in metaArr.EnumerateArray())
                    {
                        if (m.GetArrayLength() != 2) continue;
                        string k = m[0].GetString();
                        if (k == "musicName") titles = ReadJsonStringArray(m[1]);
                        else if (k == "artists") artists = ReadJsonStringArray(m[1]);
                        else if (k == "album") albums = ReadJsonStringArray(m[1]);
                    }
                    loaded.Add(new AmllIndexEntry { RawFile = rawFile, Titles = titles, Artists = artists, Albums = albums });
                }
            }
            catch { }

            lock (AmllIndexLock)
            {
                AmllIndex.Clear();
                AmllIndex.AddRange(loaded);
                _amllIndexLoaded = true;
            }
        }

        private static string[] ReadJsonStringArray(JsonElement arr)
        {
            if (arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() == 0) return Array.Empty<string>();
            var list = new List<string>(arr.GetArrayLength());
            foreach (var e in arr.EnumerateArray())
            {
                string s = e.GetString();
                if (!string.IsNullOrWhiteSpace(s)) list.Add(s);
            }
            return list.ToArray();
        }

        private static async Task<LyricsSearchResult> TrySearchLrcLibAsync(string title, string artist, string album, double durationSec, CancellationToken ct)
        {
            try
            {
                var url = new StringBuilder("https://lrclib.net/api/get?track_name=");
                url.Append(Uri.EscapeDataString(title));
                if (!string.IsNullOrWhiteSpace(artist)) url.Append("&artist_name=").Append(Uri.EscapeDataString(artist));
                if (!string.IsNullOrWhiteSpace(album)) url.Append("&album_name=").Append(Uri.EscapeDataString(album));
                if (durationSec > 1.0) url.Append("&duration=").Append((int)Math.Round(durationSec));

                using (var resp = await Http.GetAsync(url.ToString(), ct).ConfigureAwait(false))
                {
                    if (resp.IsSuccessStatusCode)
                    {
                        string json = await ReadUtf8Async(resp, ct).ConfigureAwait(false);
                        using var doc = JsonDocument.Parse(json);
                        var parsed = ExtractLrcLibElement(doc.RootElement);
                        if (parsed != null && parsed.Count > 0)
                            return MakeResult("LRCLIB", parsed);
                    }
                }

                string query = string.IsNullOrWhiteSpace(artist) ? title : $"{artist} {title}";
                using (var sResp = await Http.GetAsync("https://lrclib.net/api/search?q=" + Uri.EscapeDataString(query), ct).ConfigureAwait(false))
                {
                    if (!sResp.IsSuccessStatusCode) return null;
                    string sJson = await ReadUtf8Async(sResp, ct).ConfigureAwait(false);
                    using var sDoc = JsonDocument.Parse(sJson);
                    if (sDoc.RootElement.ValueKind != JsonValueKind.Array) return null;

                    List<LyricLine> plainFallback = null;
                    foreach (var item in sDoc.RootElement.EnumerateArray())
                    {
                        var lines = ExtractLrcLibElement(item);
                        if (lines == null || lines.Count == 0) continue;
                        if (lines.Any(l => l.TimestampSec >= 0)) return MakeResult("LRCLIB", lines);
                        plainFallback ??= lines;
                    }
                    if (plainFallback != null) return MakeResult("LRCLIB (Plain)", plainFallback);
                }
            }
            catch { }
            return null;
        }

        private static List<LyricLine> ExtractLrcLibElement(JsonElement el)
        {
            string synced = el.TryGetProperty("syncedLyrics", out var sProp) && sProp.ValueKind == JsonValueKind.String ? sProp.GetString() : null;
            string plain = el.TryGetProperty("plainLyrics", out var pProp) && pProp.ValueKind == JsonValueKind.String ? pProp.GetString() : null;
            return !string.IsNullOrWhiteSpace(synced)
                ? LyricsParser.ParseAuto(synced)
                : (!string.IsNullOrWhiteSpace(plain) ? LyricsParser.ParseAuto(plain) : null);
        }

        private static async Task<LyricsSearchResult> TrySearchNeteaseAsync(string title, string artist, CancellationToken ct)
        {
            try
            {
                string q = string.IsNullOrWhiteSpace(artist) ? title : $"{title} {artist}";
                using var req = new HttpRequestMessage(HttpMethod.Get,
                    $"https://music.163.com/api/search/get/web?s={Uri.EscapeDataString(q)}&type=1&offset=0&total=true&limit=5");
                req.Headers.TryAddWithoutValidation("Referer", "https://music.163.com/");
                using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return null;

                string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("result", out var res) ||
                    !res.TryGetProperty("songs", out var songs) || songs.GetArrayLength() == 0)
                    return null;

                long bestId = 0;
                int bestScore = -1;
                foreach (var song in songs.EnumerateArray())
                {
                    if (!song.TryGetProperty("id", out var idProp)) continue;
                    string st = song.TryGetProperty("name", out var nProp) ? nProp.GetString() ?? "" : "";
                    var artistList = new List<string>();
                    if (song.TryGetProperty("artists", out var aArr))
                    {
                        foreach (var a in aArr.EnumerateArray())
                            if (a.TryGetProperty("name", out var an)) artistList.Add(an.GetString() ?? "");
                    }
                    int sc = ScoreMetadataMatch(title, artist, "", new[] { st }, artistList.ToArray(), Array.Empty<string>());
                    if (sc > bestScore) { bestScore = sc; bestId = idProp.GetInt64(); }
                }

                if (bestId <= 0 || bestScore < 45) return null;

                using var lReq = new HttpRequestMessage(HttpMethod.Get,
                    $"https://music.163.com/api/song/lyric?id={bestId}&lv=1&kv=1&tv=1&yv=1&rv=1");
                lReq.Headers.TryAddWithoutValidation("Referer", "https://music.163.com/");
                using var lResp = await Http.SendAsync(lReq, ct).ConfigureAwait(false);
                if (!lResp.IsSuccessStatusCode) return null;

                string lJson = await lResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var lDoc = JsonDocument.Parse(lJson);
                string yrc = lDoc.RootElement.TryGetProperty("yrc", out var yEl) && yEl.TryGetProperty("lyric", out var yl) ? yl.GetString() : null;
                string lrc = lDoc.RootElement.TryGetProperty("lrc", out var lEl) && lEl.TryGetProperty("lyric", out var ll) ? ll.GetString() : null;
                string tr = lDoc.RootElement.TryGetProperty("tlyric", out var tEl) && tEl.TryGetProperty("lyric", out var tl) ? tl.GetString() : null;
                string roma = lDoc.RootElement.TryGetProperty("romalrc", out var rEl) && rEl.TryGetProperty("lyric", out var rl) ? rl.GetString() : null;

                string primary = !string.IsNullOrWhiteSpace(yrc) ? yrc : lrc;
                if (string.IsNullOrWhiteSpace(primary)) return null;

                var lines = LyricsParser.ParseAuto(primary, tr, roma);
                return lines.Count > 0 ? MakeResult(!string.IsNullOrWhiteSpace(yrc) ? "Netease YRC" : "Netease", lines) : null;
            }
            catch { return null; }
        }

        private static async Task<LyricsSearchResult> TrySearchKugouAsync(string title, string artist, double durationSec, CancellationToken ct)
        {
            try
            {
                string q = string.IsNullOrWhiteSpace(artist) ? title : $"{artist} - {title}";
                int durMs = Math.Max(0, (int)Math.Round(durationSec * 1000.0));
                string url = $"https://lyrics.kugou.com/search?ver=1&man=yes&client=pc&keyword={Uri.EscapeDataString(q)}&duration={durMs}";
                using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return null;

                string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("candidates", out var cands) || cands.GetArrayLength() == 0)
                    return null;

                var first = cands[0];
                string id = first.GetProperty("id").GetString();
                string accesskey = first.GetProperty("accesskey").GetString();
                if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(accesskey)) return null;

                string dlUrl = $"https://lyrics.kugou.com/download?ver=1&client=pc&id={Uri.EscapeDataString(id)}&accesskey={Uri.EscapeDataString(accesskey)}&fmt=lrc&charset=utf8";
                using var dlResp = await Http.GetAsync(dlUrl, ct).ConfigureAwait(false);
                if (!dlResp.IsSuccessStatusCode) return null;

                string dlJson = await dlResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var dlDoc = JsonDocument.Parse(dlJson);
                if (!dlDoc.RootElement.TryGetProperty("content", out var contentEl)) return null;
                string b64 = contentEl.GetString();
                if (string.IsNullOrWhiteSpace(b64)) return null;

                string rawLrc = Encoding.UTF8.GetString(Convert.FromBase64String(b64));
                var lines = LyricsParser.ParseAuto(rawLrc);
                return lines.Count > 0 ? MakeResult("Kugou", lines) : null;
            }
            catch { return null; }
        }

        private static LyricsSearchResult MakeResult(string provider, List<LyricLine> lines) => new()
        {
            ProviderName = provider,
            Lines = lines,
            HasTranslation = lines.Any(l => !string.IsNullOrEmpty(l.Translation)),
            HasRomanization = lines.Any(l => !string.IsNullOrEmpty(l.Romanization))
        };

        private static int ScoreMetadataMatch(string title, string artist, string album, string[] candTitles, string[] candArtists, string[] candAlbums)
        {
            int tScore = 0;
            string nt = NormalizeMatchToken(title);
            foreach (string ct in candTitles)
            {
                string nct = NormalizeMatchToken(ct);
                if (nct == nt && nt.Length > 0) { tScore = 60; break; }
                if (nt.Length > 2 && (nct.Contains(nt) || nt.Contains(nct))) tScore = Math.Max(tScore, 42);
            }
            if (tScore == 0) return 0;

            int aScore = 0;
            string na = NormalizeMatchToken(artist);
            if (!string.IsNullOrEmpty(na))
            {
                foreach (string ca in candArtists)
                {
                    string nca = NormalizeMatchToken(ca);
                    if (nca == na) { aScore = 30; break; }
                    if (na.Length > 1 && (nca.Contains(na) || na.Contains(nca))) aScore = Math.Max(aScore, 22);
                }
            }
            else aScore = 15;

            int alScore = 0;
            string nal = NormalizeMatchToken(album);
            if (!string.IsNullOrEmpty(nal))
            {
                foreach (string cal in candAlbums)
                {
                    if (NormalizeMatchToken(cal) == nal) { alScore = 10; break; }
                }
            }

            return tScore + aScore + alScore;
        }

        private static string NormalizeMatchToken(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            var sb = new StringBuilder(s.Length);
            foreach (char c in s.ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c)) sb.Append(c);
            }
            return sb.ToString();
        }

        private static string CleanTitle(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = Regex.Replace(raw, @"\s*[\(\[](?:official\s*(?:music\s*)?video|official\s*audio|lyric(?:s)?\s*video|lyrics|audio|hd|4k|mv|visualizer|live)[\)\]]", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\s*[\(\[](?:feat\.?|ft\.?)[^\)\]]*[\)\]]", "", RegexOptions.IgnoreCase);
            return s.Trim();
        }

        private static string CleanArtist(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = Regex.Replace(raw, @"\s*-\s*Topic$", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"VEVO$", "", RegexOptions.IgnoreCase);
            return s.Trim();
        }

        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            var sb = new StringBuilder(name.Length);
            foreach (char c in name)
                sb.Append(Path.GetInvalidFileNameChars().Contains(c) ? '_' : c);
            return sb.ToString().Trim();
        }

        private static string BuildCacheKey(string title, string artist)
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{artist.ToLowerInvariant()}|{title.ToLowerInvariant()}"));
            return Convert.ToHexString(hash, 0, 12);
        }

        private static LyricsSearchResult TryLoadFromDiskCache(string cacheKey)
        {
            try
            {
                string path = Path.Combine(CacheDir, cacheKey + ".json");
                if (!File.Exists(path)) return null;
                var dto = JsonSerializer.Deserialize<CachedLyricsDiskDto>(File.ReadAllText(path, Encoding.UTF8));
                if (dto == null || dto.Lines == null || dto.Lines.Count == 0) return null;
                // Re-try plain lyrics cache after 3 days
                if (dto.ProviderName.Contains("Plain", StringComparison.OrdinalIgnoreCase) &&
                    DateTimeOffset.UtcNow.ToUnixTimeSeconds() - dto.SavedUnixSec > 3 * 86400)
                    return null;
                LyricsParser.FinalizeEndTimes(dto.Lines);
                return new LyricsSearchResult
                {
                    ProviderName = dto.ProviderName,
                    Lines = dto.Lines,
                    HasTranslation = dto.HasTranslation,
                    HasRomanization = dto.HasRomanization
                };
            }
            catch { return null; }
        }

        private static void SaveToDiskCache(string cacheKey, LyricsSearchResult result)
        {
            try
            {
                Directory.CreateDirectory(CacheDir);
                string path = Path.Combine(CacheDir, cacheKey + ".json");
                var dto = new CachedLyricsDiskDto
                {
                    ProviderName = result.ProviderName,
                    SavedUnixSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    HasTranslation = result.HasTranslation,
                    HasRomanization = result.HasRomanization,
                    Lines = result.Lines
                };
                File.WriteAllText(path, JsonSerializer.Serialize(dto), Encoding.UTF8);
            }
            catch { }
        }

        private static async Task<string> ReadUtf8Async(HttpResponseMessage resp, CancellationToken ct)
        {
            byte[] bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            return bytes == null || bytes.Length == 0 ? "" : Encoding.UTF8.GetString(bytes);
        }
    }

    /// <summary>
    /// Fast offline phonetic romanizer supporting Gurmukhi (Punjabi), Devanagari (Hindi),
    /// Japanese Kana, Korean Hangul, Cyrillic, and Arabic/Urdu scripts cleanly.
    /// </summary>
    public static class LocalRomanizer
    {
        private static readonly string[] HangulLead = { "g", "kk", "n", "d", "tt", "r", "m", "b", "pp", "s", "ss", "", "j", "jj", "ch", "k", "t", "p", "h" };
        private static readonly string[] HangulVowel = { "a", "ae", "ya", "yae", "eo", "e", "yeo", "ye", "o", "wa", "wae", "oe", "yo", "u", "wo", "we", "wi", "yu", "eu", "ui", "i" };
        private static readonly string[] HangulTail = { "", "k", "k", "k", "n", "n", "n", "t", "l", "l", "l", "l", "l", "l", "l", "l", "m", "p", "p", "t", "t", "ng", "t", "t", "k", "t", "p", "t" };

        private static readonly Dictionary<char, string> GurmukhiMap = new()
        {
            ['ਅ']="a",['ਆ']="aa",['ਇ']="i",['ਈ']="ee",['ਉ']="u",['ਊ']="oo",['ਏ']="e",['ਐ']="ai",['ਓ']="o",['ਔ']="au",
            ['ਕ']="k",['ਖ']="kh",['ਗ']="g",['ਘ']="gh",['ਙ']="ng",['ਚ']="ch",['ਛ']="chh",['ਜ']="j",['ਝ']="jh",['ਞ']="ny",
            ['ਟ']="t",['ਠ']="th",['ਡ']="d",['ਢ']="dh",['ਣ']="n",['ਤ']="t",['ਥ']="th",['ਦ']="d",['ਧ']="dh",['ਨ']="n",
            ['ਪ']="p",['ਫ']="ph",['ਬ']="b",['ਭ']="bh",['ਮ']="m",['ਯ']="y",['ਰ']="r",['ਲ']="l",['ਵ']="v",['ੜ']="r",
            ['ਸ']="s",['ਹ']="h",['\u0A59']="kh",['\u0A5A']="gh",['\u0A5B']="z",['\u0A5C']="r",['\u0A5E']="f",['\u0A33']="l",['\u0A36']="sh",
            ['ਾ']="aa",['ਿ']="i",['ੀ']="ee",['ੁ']="u",['ੂ']="oo",['ੇ']="e",['ੈ']="ai",['ੋ']="o",['ੌ']="au",
            ['ੰ']="n",['ਂ']="n",['ੱ']="",['੍']="",['\u0A3C']=""
        };

        private static readonly Dictionary<char, string> DevanagariMap = new()
        {
            ['अ']="a",['आ']="aa",['इ']="i",['ई']="ee",['उ']="u",['ऊ']="oo",['ए']="e",['ऐ']="ai",['ओ']="o",['औ']="au",['ऋ']="ri",
            ['क']="k",['ख']="kh",['ग']="g",['घ']="gh",['ङ']="ng",['च']="ch",['छ']="chh",['ज']="j",['झ']="jh",['ञ']="ny",
            ['ट']="t",['ठ']="th",['ड']="d",['ढ']="dh",['ण']="n",['त']="t",['थ']="th",['द']="d",['ध']="dh",['न']="n",
            ['प']="p",['फ']="ph",['ब']="b",['भ']="bh",['म']="m",['य']="y",['र']="r",['ल']="l",['व']="v",
            ['श']="sh",['ष']="sh",['स']="s",['ह']="h",['\u0958']="q",['\u0959']="kh",['\u095A']="gh",['\u095B']="z",['\u095C']="r",['\u095D']="rh",['\u095E']="f",['\u095F']="yy",
            ['ा']="aa",['ि']="i",['ी']="ee",['ु']="u",['ू']="oo",['े']="e",['ै']="ai",['ो']="o",['ौ']="au",['ृ']="ri",
            ['ं']="n",['ँ']="n",['ः']="h",['्']="",['\u093C']=""
        };

        private static readonly Dictionary<char, string> KanaMap = new()
        {
            ['あ']="a",['い']="i",['う']="u",['え']="e",['お']="o",['か']="ka",['き']="ki",['く']="ku",['け']="ke",['こ']="ko",
            ['さ']="sa",['し']="shi",['す']="su",['せ']="se",['そ']="so",['た']="ta",['ち']="chi",['つ']="tsu",['て']="te",['と']="to",
            ['な']="na",['に']="ni",['ぬ']="nu",['ね']="ne",['の']="no",['は']="ha",['ひ']="hi",['ふ']="fu",['へ']="he",['ほ']="ho",
            ['ま']="ma",['み']="mi",['む']="mu",['め']="me",['も']="mo",['や']="ya",['ゆ']="yu",['よ']="yo",
            ['ら']="ra",['り']="ri",['る']="ru",['れ']="re",['ろ']="ro",['わ']="wa",['を']="wo",['ん']="n",
            ['が']="ga",['ぎ']="gi",['ぐ']="gu",['げ']="ge",['ご']="go",['ざ']="za",['じ']="ji",['ず']="zu",['ぜ']="ze",['ぞ']="zo",
            ['だ']="da",['ぢ']="ji",['づ']="zu",['で']="de",['ど']="do",['ば']="ba",['び']="bi",['ぶ']="bu",['べ']="be",['ぼ']="bo",
            ['ぱ']="pa",['ぴ']="pi",['ぷ']="pu",['ぺ']="pe",['ぽ']="po",['っ']="",
            ['ア']="a",['イ']="i",['ウ']="u",['エ']="e",['オ']="o",['カ']="ka",['キ']="ki",['ク']="ku",['ケ']="ke",['コ']="ko",
            ['サ']="sa",['シ']="shi",['ス']="su",['セ']="se",['ソ']="so",['タ']="ta",['チ']="chi",['ツ']="tsu",['テ']="te",['ト']="to",
            ['ナ']="na",['ニ']="ni",['ヌ']="nu",['ネ']="ne",['ノ']="no",['ハ']="ha",['ヒ']="hi",['フ']="fu",['ヘ']="he",['ホ']="ho",
            ['マ']="ma",['ミ']="mi",['ム']="mu",['メ']="me",['モ']="mo",['ヤ']="ya",['ユ']="yu",['ヨ']="yo",
            ['ラ']="ra",['リ']="ri",['ル']="ru",['レ']="re",['ロ']="ro",['ワ']="wa",['ヲ']="wo",['ン']="n",
            ['ガ']="ga",['ギ']="gi",['グ']="gu",['ゲ']="ge",['ゴ']="go",['ザ']="za",['ジ']="ji",['ズ']="zu",['ゼ']="ze",['ゾ']="zo",
            ['ダ']="da",['バ']="ba",['ビ']="bi",['ブ']="bu",['ベ']="be",['ボ']="bo",['パ']="pa",['ピ']="pi",['プ']="pu",['ペ']="pe",['ポ']="po",['ー']="-"
        };

        private static readonly Dictionary<char, string> ArabicMap = new()
        {
            ['ا']="a",['أ']="a",['إ']="i",['آ']="aa",['ب']="b",['پ']="p",['ت']="t",['ث']="th",['ج']="j",['چ']="ch",
            ['ح']="h",['خ']="kh",['د']="d",['ذ']="dh",['ر']="r",['ز']="z",['ژ']="zh",['س']="s",['ش']="sh",['ص']="s",
            ['ض']="d",['ط']="t",['ظ']="z",['ع']="'a",['غ']="gh",['ف']="f",['ق']="q",['ك']="k",['ک']="k",['گ']="g",
            ['ل']="l",['م']="m",['ن']="n",['ه']="h",['ہ']="h",['و']="w",['ي']="y",['ی']="y",['ے']="e",['ة']="a",
            ['َ']="a",['ِ']="i",['ُ']="u",['ْ']="",['ً']="an"
        };

        private static readonly Dictionary<char, string> CyrillicMap = new()
        {
            ['а']="a",['б']="b",['в']="v",['г']="g",['д']="d",['е']="e",['ё']="yo",['ж']="zh",['з']="z",['и']="i",['й']="y",
            ['к']="k",['л']="l",['м']="m",['н']="n",['о']="o",['п']="p",['р']="r",['с']="s",['т']="t",['у']="u",['ф']="f",
            ['х']="kh",['ц']="ts",['ч']="ch",['ш']="sh",['щ']="shch",['ъ']="",['ы']="y",['ь']="",['э']="e",['ю']="yu",['я']="ya"
        };

        private static bool IsIndicConsonant(char c) =>
            (c >= '\u0A15' && c <= '\u0A39') || c == '\u0A59' || c == '\u0A5A' || c == '\u0A5B' || c == '\u0A5C' || c == '\u0A5E' ||
            (c >= '\u0915' && c <= '\u0939') || (c >= '\u0958' && c <= '\u095F');

        private static bool IsIndicMatraOrVirama(char c) =>
            (c >= '\u0A3E' && c <= '\u0A4D') || c == '\u0A02' || c == '\u0A70' ||
            (c >= '\u093E' && c <= '\u094D') || c == '\u0902' || c == '\u0901';

        public static string TryRomanizeLine(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            var sb = new StringBuilder(text.Length * 2);
            bool anyConverted = false;

            for (int i = 0; i < text.Length; ++i)
            {
                char ch = text[i];
                if (ch >= 0xAC00 && ch <= 0xD7A3)
                {
                    int sIdx = ch - 0xAC00;
                    int lead = sIdx / (21 * 28);
                    int vowel = (sIdx % (21 * 28)) / 28;
                    int tail = sIdx % 28;
                    sb.Append(HangulLead[lead]).Append(HangulVowel[vowel]).Append(HangulTail[tail]);
                    anyConverted = true;
                    continue;
                }
                if (GurmukhiMap.TryGetValue(ch, out string gRom))
                {
                    sb.Append(gRom);
                    if (IsIndicConsonant(ch) && i + 1 < text.Length && !IsIndicMatraOrVirama(text[i + 1]) && text[i + 1] != ' ' && text[i + 1] != '\u0A71')
                        sb.Append('a');
                    else if (IsIndicConsonant(ch) && (i + 1 >= text.Length || text[i + 1] == ' '))
                        { }
                    anyConverted = true;
                    continue;
                }
                if (DevanagariMap.TryGetValue(ch, out string dRom))
                {
                    sb.Append(dRom);
                    if (IsIndicConsonant(ch) && i + 1 < text.Length && !IsIndicMatraOrVirama(text[i + 1]) && text[i + 1] != ' ')
                        sb.Append('a');
                    anyConverted = true;
                    continue;
                }
                if (KanaMap.TryGetValue(ch, out string kRom))
                {
                    sb.Append(kRom);
                    anyConverted = true;
                    continue;
                }
                if (ArabicMap.TryGetValue(ch, out string aRom))
                {
                    sb.Append(aRom);
                    anyConverted = true;
                    continue;
                }
                char low = char.ToLowerInvariant(ch);
                if (CyrillicMap.TryGetValue(low, out string cyRom))
                {
                    sb.Append(char.IsUpper(ch) && cyRom.Length > 0 ? char.ToUpperInvariant(cyRom[0]) + cyRom.Substring(1) : cyRom);
                    anyConverted = true;
                    continue;
                }
                sb.Append(ch);
            }

            return anyConverted ? Regex.Replace(sb.ToString(), @"\s{2,}", " ").Trim() : "";
        }
    }
}
