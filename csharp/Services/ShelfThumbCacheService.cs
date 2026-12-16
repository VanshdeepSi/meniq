using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OpenPixel.Core;
using SkiaSharp;
using Windows.Graphics.Imaging;

namespace OpenPixel.Services
{
    /// <summary>
    /// Thread-safe, background-only Shelf thumbnail decoder & LRU cache.
    /// Uses SKCodec downscaled decode for JPEGs/PNGs/WebP (so 48MP iPhone photos decode
    /// in ~100KB RAM) and Windows Imaging Component (WIC BitmapDecoder) for .HEIC/.HEIF,
    /// NEVER blocking OnPaint or holding state.SyncRoot.
    /// </summary>
    public static class ShelfThumbCacheService
    {
        private sealed class CacheEntry : IDisposable
        {
            public Bitmap GdiThumb;
            public string Base64Jpeg = "";
            public bool Unsupported;
            public long LastUsedTicks;

            public void Dispose()
            {
                try { GdiThumb?.Dispose(); } catch { }
                GdiThumb = null;
            }
        }

        private const int MaxEntries = 32;
        private static readonly object Gate = new();
        private static readonly Dictionary<string, CacheEntry> Cache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, byte> InFlight = new(StringComparer.OrdinalIgnoreCase);
        private static readonly SemaphoreSlim DecodeGate = new(2, 2);

        public static bool TryDrawCachedThumb(
            GlobalAppState state, Graphics g, string fullPath, float x, float y, float w, float h)
        {
            if (g == null || string.IsNullOrWhiteSpace(fullPath)) return false;
            lock (Gate)
            {
                if (Cache.TryGetValue(fullPath, out CacheEntry entry))
                {
                    entry.LastUsedTicks = Environment.TickCount64;
                    if (entry.GdiThumb != null)
                    {
                        try
                        {
                            var prevMode = g.InterpolationMode;
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.DrawImage(entry.GdiThumb, x, y, w, h);
                            g.InterpolationMode = prevMode;
                            return true;
                        }
                        catch (Exception ex)
                        {
                            ConfigManager.LogCrash("ShelfThumbCache.DrawImage", ex);
                            return false;
                        }
                    }
                    return false;
                }
            }

            EnqueueDecode(state, fullPath);
            return false;
        }

        public static string GetCachedBase64OrEnqueue(GlobalAppState state, string fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath)) return "";
            lock (Gate)
            {
                if (Cache.TryGetValue(fullPath, out CacheEntry entry))
                {
                    entry.LastUsedTicks = Environment.TickCount64;
                    return entry.Base64Jpeg ?? "";
                }
            }
            EnqueueDecode(state, fullPath);
            return "";
        }

        public static void Release(string fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath)) return;
            lock (Gate)
            {
                if (Cache.TryGetValue(fullPath, out CacheEntry entry))
                {
                    Cache.Remove(fullPath);
                    entry.Dispose();
                }
            }
        }

        public static void ClearAll()
        {
            lock (Gate)
            {
                foreach (var kv in Cache)
                    kv.Value.Dispose();
                Cache.Clear();
            }
        }

        public static void EnqueueDecode(GlobalAppState state, string fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath)) return;
            if (!InFlight.TryAdd(fullPath, 1)) return;

            _ = Task.Run(async () =>
            {
                bool acquired = false;
                try
                {
                    await DecodeGate.WaitAsync().ConfigureAwait(false);
                    acquired = true;
                    if (!File.Exists(fullPath)) return;

                    CacheEntry built = await DecodeThumbnailEntryAsync(fullPath).ConfigureAwait(false);
                    if (built == null)
                        built = new CacheEntry { Unsupported = true, LastUsedTicks = Environment.TickCount64 };

                    lock (Gate)
                    {
                        if (Cache.TryGetValue(fullPath, out CacheEntry prev))
                        {
                            Cache.Remove(fullPath);
                            prev.Dispose();
                        }
                        EvictIfNeededLocked();
                        built.LastUsedTicks = Environment.TickCount64;
                        Cache[fullPath] = built;
                    }

                    if (!built.Unsupported && state != null)
                    {
                        WindowsSystemHooks.RequestUiWake();
                        MeniqLinkProtocol.BroadcastSnapshot(state, "shelf");
                    }
                }
                catch (Exception ex)
                {
                    ConfigManager.LogCrash("ShelfThumbCache.EnqueueDecode:" + Path.GetFileName(fullPath), ex);
                    lock (Gate)
                    {
                        if (!Cache.ContainsKey(fullPath))
                            Cache[fullPath] = new CacheEntry { Unsupported = true, LastUsedTicks = Environment.TickCount64 };
                    }
                }
                finally
                {
                    if (acquired)
                    {
                        try { DecodeGate.Release(); } catch { }
                    }
                    InFlight.TryRemove(fullPath, out _);
                }
            });
        }

        private static void EvictIfNeededLocked()
        {
            while (Cache.Count >= MaxEntries)
            {
                string oldestKey = null;
                long oldestTicks = long.MaxValue;
                foreach (var kv in Cache)
                {
                    if (kv.Value.LastUsedTicks < oldestTicks)
                    {
                        oldestTicks = kv.Value.LastUsedTicks;
                        oldestKey = kv.Key;
                    }
                }
                if (oldestKey == null) break;
                if (Cache.TryGetValue(oldestKey, out CacheEntry old))
                {
                    Cache.Remove(oldestKey);
                    old.Dispose();
                }
            }
        }

        private static async Task<CacheEntry> DecodeThumbnailEntryAsync(string fullPath)
        {
            SKBitmap decoded = TryDecodeWithSkCodec(fullPath, maxDim: 160);
            if (decoded == null)
                decoded = await TryDecodeWithWicAsync(fullPath, maxDim: 160).ConfigureAwait(false);

            if (decoded == null) return null;
            try
            {
                using SKBitmap thumbSk = RenderCoverThumbnail(decoded, 96, 96);
                if (thumbSk == null) return null;

                string b64 = "";
                using (SKImage img = SKImage.FromBitmap(thumbSk))
                using (SKData jpg = img.Encode(SKEncodedImageFormat.Jpeg, 78))
                {
                    if (jpg != null) b64 = Convert.ToBase64String(jpg.ToArray());
                }

                Bitmap gdi = ConvertSkBitmapToGdi(thumbSk);
                return new CacheEntry
                {
                    GdiThumb = gdi,
                    Base64Jpeg = b64,
                    Unsupported = gdi == null && string.IsNullOrEmpty(b64)
                };
            }
            finally
            {
                decoded.Dispose();
            }
        }

        private static SKBitmap TryDecodeWithSkCodec(string fullPath, int maxDim)
        {
            try
            {
                using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var skStream = new SKManagedStream(fs, disposeManagedStream: false);
                using var codec = SKCodec.Create(skStream);
                if (codec == null) return null;

                var info = codec.Info;
                if (info.Width <= 0 || info.Height <= 0) return null;

                float desiredScale = MathF.Min(1.0f, maxDim / (float)Math.Max(info.Width, info.Height));
                SKSizeI scaledSize = codec.GetScaledDimensions(desiredScale);
                int w = Math.Max(1, scaledSize.Width);
                int h = Math.Max(1, scaledSize.Height);

                var dstInfo = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
                var bmp = new SKBitmap(dstInfo);
                SKCodecResult rc = codec.GetPixels(dstInfo, bmp.GetPixels());
                if (rc != SKCodecResult.Success && rc != SKCodecResult.IncompleteInput)
                {
                    bmp.Dispose();
                    return null;
                }
                return ApplyExifOrientation(bmp, codec.EncodedOrigin);
            }
            catch
            {
                return null;
            }
        }

        internal static async Task<SKBitmap> TryDecodeWithWicAsync(string fullPath, int maxDim)
        {
            try
            {
                using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var ras = fs.AsRandomAccessStream();
                BitmapDecoder decoder = await BitmapDecoder.CreateAsync(ras).AsTask().ConfigureAwait(false);
                if (decoder == null || decoder.PixelWidth == 0 || decoder.PixelHeight == 0)
                    return null;

                uint ow = decoder.OrientedPixelWidth;
                uint oh = decoder.OrientedPixelHeight;
                double ratio = Math.Min(1.0, maxDim / (double)Math.Max(ow, oh));
                uint sw = Math.Max(1u, (uint)Math.Round(decoder.PixelWidth * ratio));
                uint sh = Math.Max(1u, (uint)Math.Round(decoder.PixelHeight * ratio));

                var transform = new BitmapTransform
                {
                    ScaledWidth = sw,
                    ScaledHeight = sh,
                    InterpolationMode = BitmapInterpolationMode.Fant
                };

                PixelDataProvider provider = await decoder.GetPixelDataAsync(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Premultiplied,
                    transform,
                    ExifOrientationMode.RespectExifOrientation,
                    ColorManagementMode.DoNotColorManage).AsTask().ConfigureAwait(false);

                byte[] pixels = provider.DetachPixelData();
                uint dw = ratio >= 0.999 ? ow : (uint)Math.Max(1, Math.Round(ow * ratio));
                uint dh = ratio >= 0.999 ? oh : (uint)Math.Max(1, Math.Round(oh * ratio));
                if (pixels == null || pixels.Length < (int)(dw * dh * 4))
                {
                    // Use transform dimensions when Exif orientation didn't swap axes
                    dw = sw;
                    dh = sh;
                }
                if (pixels == null || pixels.Length < (int)(dw * dh * 4))
                    return null;

                var info = new SKImageInfo((int)dw, (int)dh, SKColorType.Bgra8888, SKAlphaType.Premul);
                var bmp = new SKBitmap(info);
                System.Runtime.InteropServices.Marshal.Copy(pixels, 0, bmp.GetPixels(), (int)(dw * dh * 4));
                return bmp;
            }
            catch
            {
                return null;
            }
        }

        private static SKBitmap ApplyExifOrientation(SKBitmap bmp, SKEncodedOrigin origin)
        {
            if (bmp == null) return null;
            if (origin == SKEncodedOrigin.TopLeft || origin == SKEncodedOrigin.Default)
                return bmp;

            bool swap = origin is SKEncodedOrigin.RightTop or SKEncodedOrigin.LeftBottom
                or SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightBottom;
            int outW = swap ? bmp.Height : bmp.Width;
            int outH = swap ? bmp.Width : bmp.Height;

            var rotated = new SKBitmap(new SKImageInfo(outW, outH, SKColorType.Bgra8888, SKAlphaType.Premul));
            using var canvas = new SKCanvas(rotated);
            canvas.Clear(SKColors.Transparent);
            switch (origin)
            {
                case SKEncodedOrigin.RightTop: // 90 CW
                    canvas.Translate(outW, 0);
                    canvas.RotateDegrees(90);
                    break;
                case SKEncodedOrigin.BottomRight: // 180
                    canvas.Translate(outW, outH);
                    canvas.RotateDegrees(180);
                    break;
                case SKEncodedOrigin.LeftBottom: // 270 CW
                    canvas.Translate(0, outH);
                    canvas.RotateDegrees(270);
                    break;
                default:
                    rotated.Dispose();
                    return bmp;
            }
            using (var bmpImg = SKImage.FromBitmap(bmp))
                canvas.DrawImage(bmpImg, 0, 0, new SKSamplingOptions(SKFilterMode.Linear));
            canvas.Flush();
            bmp.Dispose();
            return rotated;
        }

        private static SKBitmap RenderCoverThumbnail(SKBitmap src, int dstW, int dstH)
        {
            if (src == null || src.Width <= 0 || src.Height <= 0) return null;
            var outBmp = new SKBitmap(new SKImageInfo(dstW, dstH, SKColorType.Bgra8888, SKAlphaType.Premul));
            using var canvas = new SKCanvas(outBmp);
            canvas.Clear(SKColors.Transparent);

            float scale = MathF.Max(dstW / (float)src.Width, dstH / (float)src.Height);
            float dw = src.Width * scale;
            float dh = src.Height * scale;
            var dstRect = new SKRect((dstW - dw) * 0.5f, (dstH - dh) * 0.5f, (dstW + dw) * 0.5f, (dstH + dh) * 0.5f);

            using var paint = new SKPaint { IsAntialias = true };
            using var img = SKImage.FromBitmap(src);
            canvas.DrawImage(img, dstRect, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
            canvas.Flush();
            return outBmp;
        }

        private static Bitmap ConvertSkBitmapToGdi(SKBitmap src)
        {
            if (src == null || src.Width <= 0 || src.Height <= 0) return null;
            Bitmap bmp = null;
            try
            {
                bmp = new Bitmap(src.Width, src.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                var bd = bmp.LockBits(
                    new Rectangle(0, 0, src.Width, src.Height),
                    System.Drawing.Imaging.ImageLockMode.WriteOnly,
                    System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                try
                {
                    int bytes = src.RowBytes * src.Height;
                    byte[] raw = new byte[bytes];
                    System.Runtime.InteropServices.Marshal.Copy(src.GetPixels(), raw, 0, bytes);
                    System.Runtime.InteropServices.Marshal.Copy(raw, 0, bd.Scan0, Math.Min(bytes, bd.Stride * src.Height));
                }
                finally
                {
                    bmp.UnlockBits(bd);
                }
                return bmp;
            }
            catch
            {
                try { bmp?.Dispose(); } catch { }
                return null;
            }
        }
    }
}
