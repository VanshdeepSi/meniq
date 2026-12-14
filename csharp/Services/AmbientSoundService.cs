using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace OpenPixel.Services
{
    public enum AmbientSoundMode
    {
        Off = 0,
        SoftRain = 1,
        BrownNoise = 2,
        VinylCrackle = 3
    }

    /// <summary>
    /// Zero-asset procedural stereo ambient soundscape synthesizer backed by WinMM waveOut.
    /// Produces 0% CPU when Off and streams Soft Rain, Deep Brown Noise, or Lo-Fi Vinyl Crackle.
    /// </summary>
    public static class AmbientSoundService
    {
        private const int SampleRate = 44100;
        private const int Channels = 2;
        private const int BufferFrames = 4096;
        private const int BufferBytes = BufferFrames * Channels * sizeof(short);
        private const int BufferCount = 3;

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEHDR
        {
            public IntPtr lpData;
            public uint dwBufferLength;
            public uint dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags;
            public uint dwLoops;
            public IntPtr lpNext;
            public IntPtr reserved;
        }

        [DllImport("winmm.dll")] private static extern int waveOutOpen(out IntPtr hwo, int uDeviceID, ref WAVEFORMATEX lpFormat, IntPtr dwCallback, IntPtr dwInstance, int fdwOpen);
        [DllImport("winmm.dll")] private static extern int waveOutClose(IntPtr hwo);
        [DllImport("winmm.dll")] private static extern int waveOutReset(IntPtr hwo);
        [DllImport("winmm.dll")] private static extern int waveOutPrepareHeader(IntPtr hwo, IntPtr lpWaveHdr, int uSize);
        [DllImport("winmm.dll")] private static extern int waveOutUnprepareHeader(IntPtr hwo, IntPtr lpWaveHdr, int uSize);
        [DllImport("winmm.dll")] private static extern int waveOutWrite(IntPtr hwo, IntPtr lpWaveHdr, int uSize);

        private static readonly object Gate = new();
        private static AmbientSoundMode _mode = AmbientSoundMode.Off;
        private static float _volume01 = 0.45f;
        private static Thread _worker;
        private static CancellationTokenSource _cts;

        public static AmbientSoundMode CurrentMode { get { lock (Gate) return _mode; } }
        public static float Volume01 { get { lock (Gate) return _volume01; } }

        public static string DisplayName(AmbientSoundMode m) => m switch
        {
            AmbientSoundMode.SoftRain => "Rain",
            AmbientSoundMode.BrownNoise => "Brown",
            AmbientSoundMode.VinylCrackle => "Vinyl",
            _ => "Off"
        };

        public static AmbientSoundMode CycleMode()
        {
            AmbientSoundMode next;
            lock (Gate)
            {
                next = (AmbientSoundMode)(((int)_mode + 1) % 4);
            }
            SetMode(next, _volume01);
            return next;
        }

        public static void SetMode(AmbientSoundMode mode, float volume01 = 0.45f)
        {
            lock (Gate)
            {
                _volume01 = Math.Clamp(volume01, 0.0f, 1.0f);
                if (_mode == mode && _worker != null && _worker.IsAlive) return;
                _mode = mode;

                _cts?.Cancel();
                _cts?.Dispose();
                _cts = null;

                if (mode == AmbientSoundMode.Off) return;

                _cts = new CancellationTokenSource();
                var tok = _cts.Token;
                _worker = new Thread(() => AudioLoop(tok))
                {
                    IsBackground = true,
                    Name = "meniq.AmbientAudio",
                    Priority = ThreadPriority.BelowNormal
                };
                _worker.Start();
            }
        }

        public static void Stop() => SetMode(AmbientSoundMode.Off, _volume01);

        private static void AudioLoop(CancellationToken ct)
        {
            IntPtr hWave = IntPtr.Zero;
            IntPtr[] hdrPtrs = new IntPtr[BufferCount];
            IntPtr[] dataPtrs = new IntPtr[BufferCount];
            int hdrSize = Marshal.SizeOf<WAVEHDR>();

            try
            {
                var fmt = new WAVEFORMATEX
                {
                    wFormatTag = 1,
                    nChannels = Channels,
                    nSamplesPerSec = SampleRate,
                    wBitsPerSample = 16,
                    nBlockAlign = Channels * sizeof(short),
                    nAvgBytesPerSec = SampleRate * Channels * sizeof(short),
                    cbSize = 0
                };
                if (waveOutOpen(out hWave, -1 /* WAVE_MAPPER */, ref fmt, IntPtr.Zero, IntPtr.Zero, 0) != 0 || hWave == IntPtr.Zero)
                    return;

                for (int i = 0; i < BufferCount; ++i)
                {
                    dataPtrs[i] = Marshal.AllocHGlobal(BufferBytes);
                    hdrPtrs[i] = Marshal.AllocHGlobal(hdrSize);
                    var hdr = new WAVEHDR { lpData = dataPtrs[i], dwBufferLength = BufferBytes };
                    Marshal.StructureToPtr(hdr, hdrPtrs[i], false);
                    waveOutPrepareHeader(hWave, hdrPtrs[i], hdrSize);
                    FillBuffer(dataPtrs[i]);
                    waveOutWrite(hWave, hdrPtrs[i], hdrSize);
                }

                while (!ct.IsCancellationRequested)
                {
                    bool anySubmitted = false;
                    for (int i = 0; i < BufferCount && !ct.IsCancellationRequested; ++i)
                    {
                        var hdr = Marshal.PtrToStructure<WAVEHDR>(hdrPtrs[i]);
                        if ((hdr.dwFlags & 0x1 /* WHDR_DONE */) != 0)
                        {
                            FillBuffer(dataPtrs[i]);
                            waveOutWrite(hWave, hdrPtrs[i], hdrSize);
                            anySubmitted = true;
                        }
                    }
                    Thread.Sleep(anySubmitted ? 20 : 35);
                }
            }
            catch { }
            finally
            {
                if (hWave != IntPtr.Zero)
                {
                    try { waveOutReset(hWave); } catch { }
                    for (int i = 0; i < BufferCount; ++i)
                    {
                        if (hdrPtrs[i] != IntPtr.Zero)
                        {
                            try { waveOutUnprepareHeader(hWave, hdrPtrs[i], hdrSize); } catch { }
                            Marshal.FreeHGlobal(hdrPtrs[i]);
                        }
                        if (dataPtrs[i] != IntPtr.Zero)
                            Marshal.FreeHGlobal(dataPtrs[i]);
                    }
                    try { waveOutClose(hWave); } catch { }
                }
            }
        }

        private static double _brownL = 0, _brownR = 0;
        private static double _pinkL0 = 0, _pinkL1 = 0, _pinkL2 = 0;
        private static double _pinkR0 = 0, _pinkR1 = 0, _pinkR2 = 0;
        private static double _dropL = 0, _dropR = 0;
        private static uint _rng = 0x12345678u;

        private static float NextSigned()
        {
            _rng ^= _rng << 13;
            _rng ^= _rng >> 17;
            _rng ^= _rng << 5;
            return ((_rng & 0xFFFF) / 32768.0f) - 1.0f;
        }

        private static unsafe void FillBuffer(IntPtr dst)
        {
            AmbientSoundMode mode;
            float vol;
            lock (Gate)
            {
                mode = _mode;
                vol = _volume01;
            }
            short* p = (short*)dst.ToPointer();
            float gain = vol * 9800.0f;

            for (int i = 0; i < BufferFrames; ++i)
            {
                float wL = NextSigned();
                float wR = NextSigned();
                float sL = 0f, sR = 0f;

                if (mode == AmbientSoundMode.BrownNoise)
                {
                    _brownL = (_brownL + 0.024 * wL) / 1.024;
                    _brownR = (_brownR + 0.024 * wR) / 1.024;
                    sL = (float)(_brownL * 3.1);
                    sR = (float)(_brownR * 3.1);
                }
                else if (mode == AmbientSoundMode.SoftRain)
                {
                    _pinkL0 = 0.997 * _pinkL0 + 0.029 * wL;
                    _pinkL1 = 0.985 * _pinkL1 + 0.032 * wL;
                    _pinkL2 = 0.950 * _pinkL2 + 0.048 * wL;
                    _pinkR0 = 0.997 * _pinkR0 + 0.029 * wR;
                    _pinkR1 = 0.985 * _pinkR1 + 0.032 * wR;
                    _pinkR2 = 0.950 * _pinkR2 + 0.048 * wR;
                    if ((_rng & 0x3FFF) == 1) _dropL = 0.45 * NextSigned();
                    if ((_rng & 0x3FFF) == 2) _dropR = 0.45 * NextSigned();
                    _dropL *= 0.96;
                    _dropR *= 0.96;
                    sL = (float)((_pinkL0 + _pinkL1 + _pinkL2) * 0.65 + _dropL * 0.35 + wL * 0.06);
                    sR = (float)((_pinkR0 + _pinkR1 + _pinkR2) * 0.65 + _dropR * 0.35 + wR * 0.06);
                }
                else if (mode == AmbientSoundMode.VinylCrackle)
                {
                    _brownL = (_brownL + 0.03 * wL) / 1.03;
                    _brownR = (_brownR + 0.03 * wR) / 1.03;
                    if ((_rng & 0x1FFF) == 7) _dropL = 0.72 * NextSigned();
                    if ((_rng & 0x1FFF) == 13) _dropR = 0.72 * NextSigned();
                    _dropL *= 0.76;
                    _dropR *= 0.76;
                    sL = (float)(_brownL * 1.4 + _dropL * 0.48 + wL * 0.025);
                    sR = (float)(_brownR * 1.4 + _dropR * 0.48 + wR * 0.025);
                }

                p[i * 2] = (short)Math.Clamp((int)(sL * gain), -30000, 30000);
                p[i * 2 + 1] = (short)Math.Clamp((int)(sR * gain), -30000, 30000);
            }
        }
    }
}
