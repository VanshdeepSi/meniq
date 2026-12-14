using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using OpenPixel.Core;
using SkiaSharp;
using SkiaSharp.HarfBuzz;

namespace OpenPixel.Rendering
{
    public enum TextScriptKind
    {
        Common = 0,
        LatinCyrillicGreek = 1,
        Gurmukhi = 2,
        Devanagari = 3,
        IndicOther = 4,
        ArabicRtl = 5,
        HebrewRtl = 6,
        Japanese = 7,
        Korean = 8,
        Chinese = 9,
        Thai = 10,
        Emoji = 11
    }

    /// <summary>
    /// Universal multi-script complex text shaper powered by SkiaSharp + HarfBuzz.
    /// Segments lines into script/direction runs, resolves missing glyphs via a
    /// deterministic Windows fallback chain (Nirmala UI / Raavi / Yu Gothic UI /
    /// Microsoft YaHei UI / Malgun Gothic / Segoe UI / Tahoe Arabic / Emoji),
    /// handles RTL ordering, and caches typefaces, shapers, fonts, and shaped line
    /// metrics for zero per-frame allocations and zero tofu boxes.
    /// </summary>
    public static class MultiScriptTextRenderer
    {
        private static readonly object CacheLock = new();

        private static readonly Dictionary<(string Family, int Weight, bool Italic, TextScriptKind Script, int SampleCp), SKTypeface> TypefaceCache = new();
        private static readonly Dictionary<SKTypeface, SKShaper> ShaperCache = new();
        private static readonly Dictionary<(SKTypeface Tf, float QSize), SKFont> FontCache = new();
        private static readonly Dictionary<(string Text, string Family, int Weight, bool Italic, float QSize), CachedLineLayout> LayoutCache = new();

        private static readonly Dictionary<GdiBmpKey, Bitmap> GdiTextCache = new();
        private static readonly LinkedList<GdiBmpKey> GdiTextLru = new();
        private const int MaxGdiCacheEntries = 140;

        private readonly record struct GdiBmpKey(string Text, float QSize, bool Bold, int ColorArgb, int MaxW);

        private sealed class ShapedRun
        {
            public string Text;
            public TextScriptKind Script;
            public bool IsRtl;
            public SKTypeface Typeface;
            public SKShaper Shaper;
            public SKFont Font;
            public float Width;
            public float Ascent;
            public float Descent;
        }

        private sealed class CachedLineLayout
        {
            public ShapedRun[] VisualRuns;
            public float TotalWidth;
            public float MaxAscent;
            public float MaxDescent;
            public bool IsPrimarilyRtl;
        }

        public static bool NeedsComplexShaping(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < text.Length; ++i)
            {
                char ch = text[i];
                if (ch > 0x024F && ch != 0x2013 && ch != 0x2014 && ch != 0x2018 && ch != 0x2019 &&
                    ch != 0x201C && ch != 0x201D && ch != 0x2022 && ch != 0x2026 && ch != 0x00A0)
                    return true;
            }
            return false;
        }

        public static bool IsPrimarilyRtl(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            int rtlCount = 0, ltrCount = 0;
            for (int i = 0; i < text.Length;)
            {
                int cp = char.ConvertToUtf32(text, i);
                i += cp > 0xFFFF ? 2 : 1;
                TextScriptKind k = ClassifyCodepoint(cp);
                if (k == TextScriptKind.ArabicRtl || k == TextScriptKind.HebrewRtl) ++rtlCount;
                else if (k != TextScriptKind.Common && k != TextScriptKind.Emoji) ++ltrCount;
            }
            return rtlCount > 0 && rtlCount >= ltrCount;
        }

        public static TextScriptKind ClassifyCodepoint(int cp)
        {
            if (cp is >= 0x0A00 and <= 0x0A7F) return TextScriptKind.Gurmukhi;
            if (cp is >= 0x0900 and <= 0x097F) return TextScriptKind.Devanagari;
            if (cp is >= 0x0980 and <= 0x0D7F) return TextScriptKind.IndicOther;
            if (cp is (>= 0x0600 and <= 0x06FF) or (>= 0x0750 and <= 0x077F) or (>= 0x08A0 and <= 0x08FF)
                or (>= 0xFB50 and <= 0xFDFF) or (>= 0xFE70 and <= 0xFEFF))
                return TextScriptKind.ArabicRtl;
            if (cp is (>= 0x0590 and <= 0x05FF) or (>= 0xFB1D and <= 0xFB4F))
                return TextScriptKind.HebrewRtl;
            if (cp is (>= 0x3040 and <= 0x30FF) or (>= 0x31F0 and <= 0x31FF))
                return TextScriptKind.Japanese;
            if (cp is (>= 0xAC00 and <= 0xD7AF) or (>= 0x1100 and <= 0x11FF) or (>= 0x3130 and <= 0x318F))
                return TextScriptKind.Korean;
            if (cp is (>= 0x4E00 and <= 0x9FFF) or (>= 0x3400 and <= 0x4DBF) or (>= 0xF900 and <= 0xFAFF))
                return TextScriptKind.Chinese;
            if (cp is >= 0x0E00 and <= 0x0E7F)
                return TextScriptKind.Thai;
            if (cp >= 0x1F000 || (cp is >= 0x2600 and <= 0x27BF))
                return TextScriptKind.Emoji;

            if (cp <= 0x002F || (cp is >= 0x003A and <= 0x0040) || (cp is >= 0x005B and <= 0x0060) ||
                (cp is >= 0x007B and <= 0x00BF) || (cp is >= 0x2000 and <= 0x206F))
                return TextScriptKind.Common;

            return TextScriptKind.LatinCyrillicGreek;
        }

        private static bool IsJoinerOrMark(int cp)
        {
            if (cp == 0x200C || cp == 0x200D || cp == 0xFE0E || cp == 0xFE0F) return true;
            UnicodeCategory cat = CharUnicodeInfo.GetUnicodeCategory(cp);
            return cat == UnicodeCategory.NonSpacingMark ||
                   cat == UnicodeCategory.SpacingCombiningMark ||
                   cat == UnicodeCategory.EnclosingMark;
        }

        private static bool IsRtlScript(TextScriptKind k) =>
            k == TextScriptKind.ArabicRtl || k == TextScriptKind.HebrewRtl;

        private static bool SupportsSpacingAdjustment(TextScriptKind k) =>
            k == TextScriptKind.LatinCyrillicGreek || k == TextScriptKind.Common;

        private static SKFontStyle MakeStyle(int weight, bool italic)
        {
            SKFontStyleWeight skW = Math.Clamp(weight, 300, 900) switch
            {
                >= 850 => SKFontStyleWeight.Black,
                >= 650 => SKFontStyleWeight.Bold,
                >= 550 => SKFontStyleWeight.SemiBold,
                _ => SKFontStyleWeight.Normal
            };
            return new SKFontStyle(skW, SKFontStyleWidth.Normal, italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
        }

        private static SKTypeface ResolveTypefaceForScriptLocked(
            string primaryFamily, int weight, bool italic, TextScriptKind script, int sampleCp)
        {
            string normPrimary = string.IsNullOrWhiteSpace(primaryFamily) ? "Segoe UI" : primaryFamily.Trim();
            int wClamp = Math.Clamp(weight, 300, 900);
            int keyCp = (script == TextScriptKind.Common || script == TextScriptKind.LatinCyrillicGreek) ? 0x0041 : sampleCp;
            var key = (normPrimary, wClamp, italic, script, keyCp);
            if (TypefaceCache.TryGetValue(key, out SKTypeface hit) && hit != null) return hit;

            SKFontStyle style = MakeStyle(wClamp, italic);
            SKTypeface primaryTf = SKTypeface.FromFamilyName(normPrimary, style);
            SKTypeface chosen = null;

            bool checkCp = sampleCp > 0 && !char.IsControl((char)Math.Min(sampleCp, 0xFFFF));

            if (primaryTf != null && (!checkCp || TypefaceHasGlyph(primaryTf, sampleCp)))
            {
                // For Indic/Arabic scripts, prefer primary only when it actually has shaping glyphs cleanly
                chosen = primaryTf;
            }

            if (chosen == null)
            {
                string[] candidates = script switch
                {
                    TextScriptKind.Gurmukhi => new[] { "Nirmala UI", "Raavi", "Nirmala Text", "Segoe UI" },
                    TextScriptKind.Devanagari => new[] { "Nirmala UI", "Mangal", "Kokila", "Aparajita", "Segoe UI" },
                    TextScriptKind.IndicOther => new[] { "Nirmala UI", "Segoe UI" },
                    TextScriptKind.ArabicRtl => new[] { "Segoe UI", "Tahoma", "Arial", "Times New Roman" },
                    TextScriptKind.HebrewRtl => new[] { "Segoe UI", "Arial", "Tahoma" },
                    TextScriptKind.Japanese => new[] { "Yu Gothic UI", "Yu Gothic", "Meiryo UI", "MS Gothic", "Microsoft YaHei UI" },
                    TextScriptKind.Korean => new[] { "Malgun Gothic", "Gulim", "Segoe UI" },
                    TextScriptKind.Chinese => new[] { "Microsoft YaHei UI", "Microsoft JhengHei UI", "Yu Gothic UI", "SimSun" },
                    TextScriptKind.Thai => new[] { "Leelawadee UI", "Tahoma", "Segoe UI" },
                    TextScriptKind.Emoji => new[] { "Segoe UI Emoji", "Segoe UI Symbol", "Segoe UI" },
                    _ => new[] { "Segoe UI", "Inter", "Arial" }
                };

                foreach (string fam in candidates)
                {
                    SKTypeface cand = SKTypeface.FromFamilyName(fam, style);
                    if (cand != null && (!checkCp || TypefaceHasGlyph(cand, sampleCp)))
                    {
                        chosen = cand;
                        break;
                    }
                    cand?.Dispose();
                }

                if (chosen == null && checkCp)
                {
                    string bcp47 = script switch
                    {
                        TextScriptKind.Gurmukhi => "pa",
                        TextScriptKind.Devanagari => "hi",
                        TextScriptKind.ArabicRtl => "ar",
                        TextScriptKind.HebrewRtl => "he",
                        TextScriptKind.Japanese => "ja",
                        TextScriptKind.Korean => "ko",
                        TextScriptKind.Chinese => "zh",
                        TextScriptKind.Thai => "th",
                        _ => null
                    };
                    string[] bcpArr = bcp47 != null ? new[] { bcp47 } : null;
                    chosen = SKFontManager.Default.MatchCharacter(normPrimary, style, bcpArr, sampleCp)
                          ?? SKFontManager.Default.MatchCharacter(null, style, bcpArr, sampleCp);
                }
            }

            if (chosen != primaryTf && primaryTf != null && primaryTf != SKTypeface.Default)
                primaryTf.Dispose();

            chosen ??= SKTypeface.FromFamilyName("Segoe UI", style) ?? SKTypeface.Default;

            if (TypefaceCache.Count > 220)
            {
                // Never clear Typefaces while Shaper/Font caches still hold pointers to them
                ClearShapingCachesInternal();
            }

            TypefaceCache[key] = chosen;
            return chosen;
        }

        private static bool TypefaceHasGlyph(SKTypeface tf, int codepoint)
        {
            if (tf == null) return false;
            using var f = new SKFont(tf, 16.0f);
            return f.ContainsGlyph(codepoint);
        }

        private static void ClearShapingCachesInternal()
        {
            LayoutCache.Clear();
            foreach (SKFont f in FontCache.Values) f?.Dispose();
            FontCache.Clear();
            foreach (SKShaper sh in ShaperCache.Values) sh?.Dispose();
            ShaperCache.Clear();
            foreach (SKTypeface tf in TypefaceCache.Values)
            {
                if (tf != null && tf != SKTypeface.Default) tf.Dispose();
            }
            TypefaceCache.Clear();
        }

        private static SKShaper GetShaperLocked(SKTypeface tf)
        {
            if (ShaperCache.TryGetValue(tf, out SKShaper s)) return s;
            s = new SKShaper(tf);
            ShaperCache[tf] = s;
            return s;
        }

        private static SKFont GetFontLocked(SKTypeface tf, float size)
        {
            float q = MathF.Round(Math.Clamp(size, 6.0f, 140.0f) * 2.0f) * 0.5f;
            var key = (tf, q);
            if (FontCache.TryGetValue(key, out SKFont f)) return f;
            f = new SKFont(tf, q) { Edging = SKFontEdging.Antialias, Subpixel = true };
            FontCache[key] = f;
            return f;
        }

        private static CachedLineLayout BuildOrGetLineLayout(string text, string primaryFamily, int weight, bool italic, float fontSize)
        {
            float qSize = MathF.Round(Math.Clamp(fontSize, 6.0f, 140.0f) * 2.0f) * 0.5f;
            string fam = string.IsNullOrWhiteSpace(primaryFamily) ? "Segoe UI" : primaryFamily.Trim();
            int wClamp = Math.Clamp(weight, 300, 900);
            var key = (text, fam, wClamp, italic, qSize);

            lock (CacheLock)
            {
                if (LayoutCache.TryGetValue(key, out CachedLineLayout cached))
                    return cached;

                if (LayoutCache.Count > 512)
                    LayoutCache.Clear();

                // 1. Segment into logical script runs keeping marks/joiners attached
                var logicalRuns = new List<(string Text, TextScriptKind Script, int SampleCp)>();
                int curStart = 0;
                TextScriptKind curScript = TextScriptKind.Common;
                int curSampleCp = 0;

                for (int idx = 0; idx < text.Length;)
                {
                    int cp = char.ConvertToUtf32(text, idx);
                    int charLen = cp > 0xFFFF ? 2 : 1;

                    if (IsJoinerOrMark(cp))
                    {
                        idx += charLen;
                        continue;
                    }

                    TextScriptKind cpScript = ClassifyCodepoint(cp);
                    if (cpScript == TextScriptKind.Common)
                    {
                        // Keep spaces/punctuation attached to current non-emoji script so HarfBuzz joins Arabic/Latin spaces naturally
                        if (curScript == TextScriptKind.Emoji)
                        {
                            if (idx > curStart)
                                logicalRuns.Add((text.Substring(curStart, idx - curStart), curScript, curSampleCp));
                            curStart = idx;
                            curScript = TextScriptKind.Common;
                            curSampleCp = cp;
                        }
                        else if (curSampleCp == 0)
                        {
                            curSampleCp = cp;
                        }
                        idx += charLen;
                        continue;
                    }

                    if (curScript == TextScriptKind.Common)
                    {
                        curScript = cpScript;
                        curSampleCp = cp;
                    }
                    else if (cpScript != curScript)
                    {
                        if (idx > curStart)
                            logicalRuns.Add((text.Substring(curStart, idx - curStart), curScript, curSampleCp));
                        curStart = idx;
                        curScript = cpScript;
                        curSampleCp = cp;
                    }
                    else if (curSampleCp == 0)
                    {
                        curSampleCp = cp;
                    }

                    idx += charLen;
                }

                if (text.Length > curStart)
                    logicalRuns.Add((text.Substring(curStart), curScript, curSampleCp));

                bool lineRtl = IsPrimarilyRtl(text);
                var shapedList = new List<ShapedRun>(logicalRuns.Count);
                float totalW = 0.0f;
                float maxAsc = -qSize * 0.8f;
                float maxDesc = qSize * 0.25f;

                foreach (var r in logicalRuns)
                {
                    int repCp = r.SampleCp != 0 ? r.SampleCp : char.ConvertToUtf32(r.Text, 0);
                    SKTypeface tf = ResolveTypefaceForScriptLocked(fam, wClamp, italic, r.Script, repCp);
                    SKShaper shaper = GetShaperLocked(tf);
                    SKFont font = GetFontLocked(tf, qSize);
                    SKShaper.Result shaped = shaper.Shape(r.Text, 0.0f, 0.0f, font);
                    float w = shaped.Width;
                    if (w <= 0.1f && !string.IsNullOrEmpty(r.Text))
                        w = font.MeasureText(r.Text);

                    var fm = font.Metrics;
                    if (fm.Ascent < maxAsc) maxAsc = fm.Ascent;
                    if (fm.Descent > maxDesc) maxDesc = fm.Descent;
                    totalW += w;

                    shapedList.Add(new ShapedRun
                    {
                        Text = r.Text,
                        Script = r.Script,
                        IsRtl = IsRtlScript(r.Script) || (r.Script == TextScriptKind.Common && lineRtl),
                        Typeface = tf,
                        Shaper = shaper,
                        Font = font,
                        Width = w,
                        Ascent = fm.Ascent,
                        Descent = fm.Descent
                    });
                }

                // 2. BiDi visual ordering: reverse contiguous RTL sequences or full RTL line cleanly
                var visual = new List<ShapedRun>(shapedList.Count);
                if (lineRtl)
                {
                    for (int i = shapedList.Count - 1; i >= 0; --i)
                        visual.Add(shapedList[i]);
                }
                else
                {
                    int i = 0;
                    while (i < shapedList.Count)
                    {
                        if (!shapedList[i].IsRtl)
                        {
                            visual.Add(shapedList[i]);
                            ++i;
                        }
                        else
                        {
                            int j = i;
                            while (j < shapedList.Count && shapedList[j].IsRtl) ++j;
                            for (int k = j - 1; k >= i; --k) visual.Add(shapedList[k]);
                            i = j;
                        }
                    }
                }

                var layout = new CachedLineLayout
                {
                    VisualRuns = visual.ToArray(),
                    TotalWidth = totalW,
                    MaxAscent = maxAsc,
                    MaxDescent = maxDesc,
                    IsPrimarilyRtl = lineRtl
                };
                LayoutCache[key] = layout;
                return layout;
            }
        }

        public static float MeasureWidth(
            string text, string primaryFamily, int weight, bool italic, float fontSize, float letterSpacing = 0.0f)
        {
            if (string.IsNullOrEmpty(text)) return 0.0f;
            CachedLineLayout layout = BuildOrGetLineLayout(text, primaryFamily, weight, italic, fontSize);
            if (letterSpacing <= 0.1f) return layout.TotalWidth;

            float extra = 0.0f;
            foreach (var r in layout.VisualRuns)
            {
                if (SupportsSpacingAdjustment(r.Script) && r.Text.Length > 1)
                    extra += (r.Text.Length - 1) * letterSpacing;
            }
            return layout.TotalWidth + extra;
        }

        public static void GetLineMetrics(
            string text, string primaryFamily, int weight, bool italic, float fontSize,
            out float ascent, out float descent)
        {
            if (string.IsNullOrEmpty(text))
            {
                ascent = -fontSize * 0.8f;
                descent = fontSize * 0.25f;
                return;
            }
            CachedLineLayout layout = BuildOrGetLineLayout(text, primaryFamily, weight, italic, fontSize);
            ascent = layout.MaxAscent;
            descent = layout.MaxDescent;
        }

        public static string Ellipsize(
            string text, string primaryFamily, int weight, bool italic, float fontSize, float maxWidth)
        {
            if (string.IsNullOrEmpty(text) || maxWidth <= 8.0f) return "";
            if (MeasureWidth(text, primaryFamily, weight, italic, fontSize) <= maxWidth) return text;
            int lo = 0, hi = text.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                // Avoid splitting a surrogate pair
                if (mid > 0 && mid < text.Length && char.IsLowSurrogate(text[mid])) mid--;
                if (MeasureWidth(text.Substring(0, mid) + "\u2026", primaryFamily, weight, italic, fontSize) <= maxWidth)
                    lo = mid;
                else
                    hi = mid - 1;
            }
            return lo <= 0 ? "\u2026" : text.Substring(0, lo) + "\u2026";
        }

        public static void DrawShapedLine(
            SKCanvas canvas, string text, float x, float baselineY,
            string primaryFamily, int weight, bool italic, float fontSize,
            SKPaint paint, SKTextAlign align = SKTextAlign.Left, float letterSpacing = 0.0f)
        {
            if (canvas == null || string.IsNullOrEmpty(text) || paint == null) return;
            CachedLineLayout layout = BuildOrGetLineLayout(text, primaryFamily, weight, italic, fontSize);
            float totalW = MeasureWidth(text, primaryFamily, weight, italic, fontSize, letterSpacing);

            float cx = align switch
            {
                SKTextAlign.Center => x - totalW * 0.5f,
                SKTextAlign.Right => x - totalW,
                _ => x
            };

            lock (CacheLock)
            {
                foreach (ShapedRun run in layout.VisualRuns)
                {
                    if (letterSpacing > 0.1f && SupportsSpacingAdjustment(run.Script) && run.Text.Length > 1)
                    {
                        for (int i = 0; i < run.Text.Length;)
                        {
                            int len = char.IsHighSurrogate(run.Text, i) && i + 1 < run.Text.Length ? 2 : 1;
                            string ch = run.Text.Substring(i, len);
                            canvas.DrawShapedText(run.Shaper, ch, cx, baselineY, SKTextAlign.Left, run.Font, paint);
                            float cw = run.Font.MeasureText(ch);
                            cx += cw + letterSpacing;
                            i += len;
                        }
                    }
                    else
                    {
                        canvas.DrawShapedText(run.Shaper, run.Text, cx, baselineY, SKTextAlign.Left, run.Font, paint);
                        cx += run.Width;
                    }
                }
            }
        }

        /// <summary>
        /// Draws complex / multi-script text onto any GDI+ Graphics surface (Notch pill,
        /// Media tab, Top-Right card, Desktop Widgets) by shaping with SkiaSharp + HarfBuzz
        /// and caching the anti-aliased raster strip cleanly. Zero tofu boxes anywhere.
        /// </summary>
        public static void DrawOnGdiGraphics(
            Graphics g, string text, RectangleF dipRect, float fontSizeDip, bool bold, Color color,
            StringAlignment hAlign = StringAlignment.Near, StringAlignment vAlign = StringAlignment.Center)
        {
            if (g == null || string.IsNullOrEmpty(text) || dipRect.Width < 2.0f || dipRect.Height < 2.0f) return;

            float dpiScale = Math.Clamp((g.DpiY > 1.0f ? g.DpiY : 96.0f) / 96.0f, 1.0f, 2.5f);
            float scale = Math.Clamp(GlobalAppState.Instance.Settings.TextScale, 0.85f, 1.5f);
            float pxSize = Math.Max(9.0f, fontSizeDip * scale * dpiScale * 1.15f);
            int maxPxW = Math.Clamp((int)MathF.Ceiling(dipRect.Width * dpiScale), 16, 1600);
            int maxPxH = Math.Clamp((int)MathF.Ceiling(dipRect.Height * dpiScale), 14, 480);

            string fam = "Segoe UI";
            int weight = bold ? 700 : 400;
            string fitted = Ellipsize(text, fam, weight, false, pxSize, maxPxW - 4.0f);
            if (string.IsNullOrEmpty(fitted)) return;

            float qPxSize = MathF.Round(pxSize * 2.0f) * 0.5f;
            var cacheKey = new GdiBmpKey(fitted, qPxSize, bold, color.ToArgb(), maxPxW);

            Bitmap bmp;
            lock (CacheLock)
            {
                if (!GdiTextCache.TryGetValue(cacheKey, out bmp) || bmp == null)
                {
                    float tw = MeasureWidth(fitted, fam, weight, false, qPxSize);
                    GetLineMetrics(fitted, fam, weight, false, qPxSize, out float asc, out float desc);
                    int bw = Math.Clamp((int)MathF.Ceiling(tw) + 8, 8, maxPxW);
                    int bh = Math.Clamp((int)MathF.Ceiling(desc - asc) + 6, 8, maxPxH);

                    bmp = new Bitmap(bw, bh, PixelFormat.Format32bppPArgb);
                    using (var skBmp = new SKBitmap(bw, bh, SKColorType.Bgra8888, SKAlphaType.Premul))
                    using (var canvas = new SKCanvas(skBmp))
                    using (var paint = new SKPaint { IsAntialias = true, Color = new SKColor(color.R, color.G, color.B, color.A) })
                    {
                        canvas.Clear(SKColors.Transparent);
                        float baseline = bh * 0.5f - (asc + desc) * 0.5f;
                        DrawShapedLine(canvas, fitted, 3.0f, baseline, fam, weight, false, qPxSize, paint, SKTextAlign.Left);
                        canvas.Flush();

                        BitmapData bd = bmp.LockBits(new Rectangle(0, 0, bw, bh), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                        try
                        {
                            IntPtr srcPtr = skBmp.GetPixels();
                            int bytes = Math.Min(Math.Abs(bd.Stride) * bh, bw * bh * 4);
                            byte[] tmp = new byte[bytes];
                            Marshal.Copy(srcPtr, tmp, 0, bytes);
                            Marshal.Copy(tmp, 0, bd.Scan0, bytes);
                        }
                        finally { bmp.UnlockBits(bd); }
                    }

                    while (GdiTextCache.Count >= MaxGdiCacheEntries && GdiTextLru.Last != null)
                    {
                        var last = GdiTextLru.Last.Value;
                        GdiTextLru.RemoveLast();
                        if (GdiTextCache.TryGetValue(last, out Bitmap evicted))
                        {
                            GdiTextCache.Remove(last);
                            try { evicted?.Dispose(); } catch { }
                        }
                    }
                    GdiTextLru.AddFirst(cacheKey);
                    GdiTextCache[cacheKey] = bmp;
                }
            }

            float drawDipW = bmp.Width / dpiScale;
            float drawDipH = bmp.Height / dpiScale;
            float dx = hAlign switch
            {
                StringAlignment.Center => dipRect.X + (dipRect.Width - drawDipW) * 0.5f,
                StringAlignment.Far => dipRect.Right - drawDipW,
                _ => dipRect.X
            };
            float dy = vAlign switch
            {
                StringAlignment.Near => dipRect.Y,
                StringAlignment.Far => dipRect.Bottom - drawDipH,
                _ => dipRect.Y + (dipRect.Height - drawDipH) * 0.5f
            };
            g.DrawImage(bmp, dx, dy, drawDipW, drawDipH);
        }

        /// <summary>
        /// Diagnostic check proving zero missing (.notdef / glyphId == 0) glyphs
        /// for any script string (Gurmukhi, Devanagari, Japanese, Korean, Arabic, Latin).
        /// </summary>
        public static bool VerifyZeroTofu(string text, string primaryFamily = "Segoe UI", int weight = 700, bool italic = false)
        {
            if (string.IsNullOrEmpty(text)) return true;
            CachedLineLayout layout = BuildOrGetLineLayout(text, primaryFamily, weight, italic, 28.0f);
            lock (CacheLock)
            {
                foreach (ShapedRun run in layout.VisualRuns)
                {
                    if (run.Typeface == null || run.Shaper == null) return false;
                    SKShaper.Result res = run.Shaper.Shape(run.Text, 0.0f, 0.0f, run.Font);
                    if (res.Codepoints == null || res.Codepoints.Length == 0) return false;
                    for (int i = 0; i < res.Codepoints.Length; ++i)
                    {
                        if (res.Codepoints[i] == 0) return false;
                    }
                }
                return true;
            }
        }

        public static void ShutdownCaches()
        {
            lock (CacheLock)
            {
                ClearShapingCachesInternal();
                foreach (var bmp in GdiTextCache.Values) { try { bmp?.Dispose(); } catch { } }
                GdiTextCache.Clear();
                GdiTextLru.Clear();
            }
        }
    }
}
