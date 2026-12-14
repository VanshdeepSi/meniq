using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace OpenPixel.Services
{
    // ========================================================================
    // Pure Managed Demand-Driven WASAPI Loopback Audio Spectrum Analyzer
    // Uses Windows Core Audio COM interfaces (zero third-party dependencies).
    // Spins ONLY when an active Lyrics visualizer acquires it AND media is
    // playing; releases IAudioClient/threads immediately on pause or close.
    // ========================================================================
    public static class LoopbackAudioAnalyzer
    {
        public const int BarCount = 24;
        private const int FftLength = 1024;
        private const uint AUDCLNT_SHAREMODE_SHARED = 0;
        private const uint AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
        private const uint AUDCLNT_BUFFERFLAGS_SILENT = 0x2;

        private static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
        private static readonly Guid IID_IMMDeviceEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
        private static readonly Guid IID_IAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
        private static readonly Guid IID_IAudioCaptureClient = new("C8ADBD64-E71E-48a0-A4DE-185C395CD317");

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
            [PreserveSig] int GetDevice(string pwstrId, out IMMDevice ppDevice);
            [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr pClient);
            [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr pClient);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("D666063F-1587-4E43-81F1-B948E807363F")]
        private interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
            [PreserveSig] int OpenPropertyStore(int stgmAccess, out IntPtr ppProperties);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
            [PreserveSig] int GetState(out int pdwState);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2")]
        private interface IAudioClient
        {
            [PreserveSig] int Initialize(uint shareMode, uint streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr audioSessionGuid);
            [PreserveSig] int GetBufferSize(out uint pNumBufferFrames);
            [PreserveSig] int GetStreamLatency(out long phnsLatency);
            [PreserveSig] int GetCurrentPadding(out uint pNumPaddingFrames);
            [PreserveSig] int IsFormatSupported(uint shareMode, IntPtr pFormat, out IntPtr ppClosestMatch);
            [PreserveSig] int GetMixFormat(out IntPtr ppDeviceFormat);
            [PreserveSig] int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);
            [PreserveSig] int Start();
            [PreserveSig] int Stop();
            [PreserveSig] int Reset();
            [PreserveSig] int SetEventHandle(IntPtr eventHandle);
            [PreserveSig] int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317")]
        private interface IAudioCaptureClient
        {
            [PreserveSig] int GetBuffer(out IntPtr ppData, out uint pNumFramesToRead, out uint pdwFlags, out ulong pu64DevicePosition, out ulong pu64QPCPosition);
            [PreserveSig] int ReleaseBuffer(uint numFramesRead);
            [PreserveSig] int GetNextPacketSize(out uint pNumFramesInNextPacket);
        }

        private static readonly object Sync = new();
        private static readonly float[] SmoothBars = new float[BarCount];
        private static float _bassEnergy;
        private static volatile bool _running;
        private static volatile bool _rebindRequested;
        private static Thread _worker;

        private static readonly float[] SampleRing = new float[FftLength];
        private static int _ringPos;
        private static readonly float[] Hann = BuildHann();
        private static readonly float[] FftRe = new float[FftLength];
        private static readonly float[] FftIm = new float[FftLength];

        private static float[] BuildHann()
        {
            var w = new float[FftLength];
            for (int i = 0; i < FftLength; ++i)
                w[i] = 0.5f * (1.0f - MathF.Cos(2.0f * MathF.PI * i / (FftLength - 1)));
            return w;
        }

        public static void NotifyDeviceChanged()
        {
            _rebindRequested = true;
        }

        public static void SetDemanded(bool active)
        {
            lock (Sync)
            {
                if (active)
                {
                    if (!_running)
                    {
                        _running = true;
                        _rebindRequested = false;
                        _worker = new Thread(CaptureLoop) { IsBackground = true, Name = "OpenPixel.WasapiSpectrum" };
                        _worker.SetApartmentState(ApartmentState.MTA);
                        _worker.Start();
                    }
                }
                else
                {
                    _running = false;
                    Array.Clear(SmoothBars, 0, SmoothBars.Length);
                    _bassEnergy = 0.0f;
                }
            }
        }

        public static float GetSpectrumSnapshot(float[] dstBars)
        {
            lock (Sync)
            {
                if (dstBars != null)
                {
                    int n = Math.Min(dstBars.Length, SmoothBars.Length);
                    Array.Copy(SmoothBars, dstBars, n);
                }
                return _bassEnergy;
            }
        }

        private static void CaptureLoop()
        {
            while (_running)
            {
                IMMDeviceEnumerator enumerator = null;
                IMMDevice device = null;
                IAudioClient audioClient = null;
                IAudioCaptureClient captureClient = null;
                IntPtr mixFmt = IntPtr.Zero;

                try
                {
                    Type t = Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator);
                    if (t == null) { Thread.Sleep(400); continue; }
                    enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(t);
                    if (enumerator == null || enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out device) != 0 || device == null)
                    {
                        Thread.Sleep(500);
                        continue;
                    }

                    Guid iidClient = IID_IAudioClient;
                    if (device.Activate(ref iidClient, 0x17, IntPtr.Zero, out object clientObj) != 0 || clientObj is not IAudioClient ac)
                    {
                        Thread.Sleep(500);
                        continue;
                    }
                    audioClient = ac;

                    if (audioClient.GetMixFormat(out mixFmt) != 0 || mixFmt == IntPtr.Zero)
                    {
                        Thread.Sleep(400);
                        continue;
                    }

                    ushort fmtTag = (ushort)Marshal.ReadInt16(mixFmt, 0);
                    ushort channels = Math.Max((ushort)1, (ushort)Marshal.ReadInt16(mixFmt, 2));
                    int sampleRate = Math.Max(8000, Marshal.ReadInt32(mixFmt, 4));
                    ushort bitsPerSample = (ushort)Marshal.ReadInt16(mixFmt, 14);
                    bool isFloat = bitsPerSample == 32 && (fmtTag == 3 || fmtTag == 0xFFFE);

                    if (audioClient.Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_LOOPBACK, 400000 /* 40ms */, 0, mixFmt, IntPtr.Zero) != 0)
                    {
                        Thread.Sleep(400);
                        continue;
                    }

                    Guid iidCap = IID_IAudioCaptureClient;
                    if (audioClient.GetService(ref iidCap, out object capObj) != 0 || capObj is not IAudioCaptureClient cc)
                    {
                        Thread.Sleep(400);
                        continue;
                    }
                    captureClient = cc;

                    audioClient.Start();
                    _rebindRequested = false;

                    while (_running && !_rebindRequested)
                    {
                        Thread.Sleep(16);
                        if (!_running) break;

                        bool anyPacket = false;
                        while (_running && captureClient.GetNextPacketSize(out uint packetFrames) == 0 && packetFrames > 0)
                        {
                            if (captureClient.GetBuffer(out IntPtr pData, out uint numFrames, out uint flags, out _, out _) != 0)
                                break;
                            try
                            {
                                bool silent = (flags & AUDCLNT_BUFFERFLAGS_SILENT) != 0 || pData == IntPtr.Zero;
                                IngestFrames(pData, (int)numFrames, channels, bitsPerSample, isFloat, silent);
                                anyPacket = true;
                            }
                            finally
                            {
                                captureClient.ReleaseBuffer(numFrames);
                            }
                        }

                        if (anyPacket)
                            ComputeSpectrum(sampleRate);
                        else
                            DecaySpectrum();
                    }

                    try { audioClient.Stop(); } catch { }
                }
                catch
                {
                    Thread.Sleep(350);
                }
                finally
                {
                    if (mixFmt != IntPtr.Zero) Marshal.FreeCoTaskMem(mixFmt);
                    if (captureClient != null) Marshal.ReleaseComObject(captureClient);
                    if (audioClient != null) Marshal.ReleaseComObject(audioClient);
                    if (device != null) Marshal.ReleaseComObject(device);
                    if (enumerator != null) Marshal.ReleaseComObject(enumerator);
                }
            }
        }

        private static unsafe void IngestFrames(IntPtr data, int frames, int channels, int bits, bool isFloat, bool silent)
        {
            if (silent)
            {
                for (int i = 0; i < frames; ++i)
                {
                    SampleRing[_ringPos] = 0.0f;
                    _ringPos = (_ringPos + 1) & (FftLength - 1);
                }
                return;
            }

            if (isFloat)
            {
                float* ptr = (float*)data;
                for (int i = 0; i < frames; ++i)
                {
                    float sum = 0.0f;
                    int b = i * channels;
                    for (int c = 0; c < channels; ++c) sum += ptr[b + c];
                    SampleRing[_ringPos] = sum / channels;
                    _ringPos = (_ringPos + 1) & (FftLength - 1);
                }
            }
            else if (bits == 16)
            {
                short* ptr = (short*)data;
                for (int i = 0; i < frames; ++i)
                {
                    float sum = 0.0f;
                    int b = i * channels;
                    for (int c = 0; c < channels; ++c) sum += ptr[b + c] / 32768.0f;
                    SampleRing[_ringPos] = sum / channels;
                    _ringPos = (_ringPos + 1) & (FftLength - 1);
                }
            }
        }

        private static void DecaySpectrum()
        {
            lock (Sync)
            {
                for (int i = 0; i < BarCount; ++i)
                    SmoothBars[i] *= 0.84f;
                _bassEnergy *= 0.82f;
            }
        }

        private static void ComputeSpectrum(int sampleRate)
        {
            for (int i = 0; i < FftLength; ++i)
            {
                int idx = (_ringPos + i) & (FftLength - 1);
                FftRe[i] = SampleRing[idx] * Hann[i];
                FftIm[i] = 0.0f;
            }

            // In-place Cooley-Tukey radix-2 FFT
            int j = 0;
            for (int i = 0; i < FftLength; ++i)
            {
                if (i < j)
                {
                    (FftRe[i], FftRe[j]) = (FftRe[j], FftRe[i]);
                    (FftIm[i], FftIm[j]) = (FftIm[j], FftIm[i]);
                }
                int m = FftLength >> 1;
                while (m >= 1 && j >= m) { j -= m; m >>= 1; }
                j += m;
            }

            for (int len = 2; len <= FftLength; len <<= 1)
            {
                float ang = -2.0f * MathF.PI / len;
                float wLenRe = MathF.Cos(ang);
                float wLenIm = MathF.Sin(ang);
                int half = len >> 1;
                for (int i = 0; i < FftLength; i += len)
                {
                    float wRe = 1.0f, wIm = 0.0f;
                    for (int k = 0; k < half; ++k)
                    {
                        float uRe = FftRe[i + k], uIm = FftIm[i + k];
                        float vRe = FftRe[i + k + half] * wRe - FftIm[i + k + half] * wIm;
                        float vIm = FftRe[i + k + half] * wIm + FftIm[i + k + half] * wRe;
                        FftRe[i + k] = uRe + vRe;
                        FftIm[i + k] = uIm + vIm;
                        FftRe[i + k + half] = uRe - vRe;
                        FftIm[i + k + half] = uIm - vIm;
                        float nextRe = wRe * wLenRe - wIm * wLenIm;
                        wIm = wRe * wLenIm + wIm * wLenRe;
                        wRe = nextRe;
                    }
                }
            }

            int nyquistBins = FftLength / 2;
            float minFreq = 38.0f;
            float maxFreq = MathF.Min(14000.0f, sampleRate * 0.45f);
            float binHz = (float)sampleRate / FftLength;

            float bassAccum = 0.0f;
            int bassCount = 0;

            lock (Sync)
            {
                for (int b = 0; b < BarCount; ++b)
                {
                    float t0 = b / (float)BarCount;
                    float t1 = (b + 1) / (float)BarCount;
                    float f0 = minFreq * MathF.Pow(maxFreq / minFreq, t0);
                    float f1 = minFreq * MathF.Pow(maxFreq / minFreq, t1);
                    int binStart = Math.Clamp((int)MathF.Floor(f0 / binHz), 1, nyquistBins - 1);
                    int binEnd = Math.Clamp((int)MathF.Ceiling(f1 / binHz), binStart, nyquistBins - 1);

                    float peak = 0.0f;
                    for (int k = binStart; k <= binEnd; ++k)
                    {
                        float mag = MathF.Sqrt(FftRe[k] * FftRe[k] + FftIm[k] * FftIm[k]) / (FftLength * 0.25f);
                        if (mag > peak) peak = mag;
                    }

                    // Log-compression + smooth attack/release
                    float norm = Math.Clamp(MathF.Log10(1.0f + peak * 24.0f) / 1.4f, 0.0f, 1.0f);
                    float alpha = norm > SmoothBars[b] ? 0.55f : 0.24f;
                    SmoothBars[b] += (norm - SmoothBars[b]) * alpha;

                    if (b < 4)
                    {
                        bassAccum += SmoothBars[b];
                        ++bassCount;
                    }
                }
                float rawBass = bassCount > 0 ? bassAccum / bassCount : 0.0f;
                _bassEnergy += (rawBass - _bassEnergy) * (rawBass > _bassEnergy ? 0.6f : 0.22f);
            }
        }
    }
}
