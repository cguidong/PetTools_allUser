#nullable enable
using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace OffWorkWidget.WinUI;

// Native Windows WASAPI Loopback audio monitor (zero microphone permissions, zero external packages).
// Captures real-time system playback audio into 20 logarithmic frequency bands for the Neon Music Wave effect.
internal sealed unsafe class AudioSpectrumMonitor : IDisposable
{
    public const int BandCount = 20;
    private const int FftSize = 1024;
    private const uint AudclntStreamflagsLoopback = 0x00020000;
    private const uint AudclntStreamflagsEventCallback = 0x00040000;
    private const uint AudclntBufferflagsSilent = 0x2;
    private const uint ClsctxAll = 23;
    private const uint CoinitMultithreaded = 0x0;

    private static readonly Guid ClsidMMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidMMDeviceEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    private static readonly Guid IidAudioClient = new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
    private static readonly Guid IidAudioCaptureClient = new("C8ADBD64-E71E-48A0-A4DE-185C395CD317");
    private static readonly Guid SubtypeIeeeFloat = new("00000003-0000-0010-8000-00AA00389B71");
    private static readonly Guid SubtypePcm = new("00000001-0000-0010-8000-00AA00389B71");

    // COM vtable slots verified against Windows SDK mmdeviceapi.h / audioclient.h
    private const int EnumGetDefaultEndpointSlot = 4;
    private const int DeviceActivateSlot = 3;
    private const int DeviceGetIdSlot = 5;
    private const int ClientInitializeSlot = 3;
    private const int ClientGetMixFormatSlot = 8;
    private const int ClientStartSlot = 10;
    private const int ClientStopSlot = 11;
    private const int ClientSetEventHandleSlot = 13;
    private const int ClientGetServiceSlot = 14;
    private const int CaptureGetBufferSlot = 3;
    private const int CaptureReleaseBufferSlot = 4;
    private const int CaptureGetNextPacketSizeSlot = 5;

    private readonly object bandGate = new();
    private readonly float[] sharedBands = new float[BandCount];
    private readonly double[] bandMeanDb = new double[BandCount];
    private readonly ManualResetEvent stopSignal = new(false);
    private bool bandMeanInitialized;
    private float sharedLow, sharedMid, sharedHigh;
    private long lastActiveAudioTick;
    private volatile bool running;
    private bool disposed;
    private Thread? worker;

    internal void Start()
    {
        if (disposed || running) return;
        running = true;
        worker = new Thread(CaptureLoop)
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "YouPan.AudioSpectrum"
        };
        worker.Start();
    }

    internal void ReadSnapshot(float[] targetBands, out float low, out float mid, out float high, out bool isAudioActive)
    {
        lock (bandGate)
        {
            int count = Math.Min(BandCount, targetBands.Length);
            Array.Copy(sharedBands, targetBands, count);
            low = sharedLow;
            mid = sharedMid;
            high = sharedHigh;
        }
        isAudioActive = Environment.TickCount64 - Volatile.Read(ref lastActiveAudioTick) < 420;
    }

    private void CaptureLoop()
    {
        int coHr = CoInitializeEx(IntPtr.Zero, CoinitMultithreaded);
        bool coInit = coHr == 0 || coHr == 1;
        float[] ring = new float[FftSize];
        int ringPos = 0;
        double[] re = new double[FftSize];
        double[] im = new double[FftSize];
        double[] window = new double[FftSize];
        for (int i = 0; i < FftSize; i++)
            window[i] = 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (FftSize - 1)));
        float[] localBands = new float[BandCount];

        try
        {
            while (running)
            {
                IntPtr enumerator = IntPtr.Zero, device = IntPtr.Zero, client = IntPtr.Zero, capture = IntPtr.Zero, formatPtr = IntPtr.Zero;
                EventWaitHandle? audioEvent = null;
                bool started = false;
                try
                {
                    Guid clsid = ClsidMMDeviceEnumerator, iidEnum = IidMMDeviceEnumerator;
                    if (CoCreateInstance(ref clsid, IntPtr.Zero, ClsctxAll, ref iidEnum, out enumerator) != 0 || enumerator == IntPtr.Zero)
                    { SleepWithCancel(1500); continue; }

                    // eRender = 0 (playback), eConsole = 0
                    if (((delegate* unmanaged[Stdcall]<IntPtr, int, int, IntPtr*, int>)Slot(enumerator, EnumGetDefaultEndpointSlot))
                        (enumerator, 0, 0, &device) != 0 || device == IntPtr.Zero)
                    { SleepWithCancel(1500); continue; }

                    string? currentDeviceId = TryGetDeviceId(device);

                    Guid iidClient = IidAudioClient;
                    if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, IntPtr, IntPtr*, int>)Slot(device, DeviceActivateSlot))
                        (device, &iidClient, ClsctxAll, IntPtr.Zero, &client) != 0 || client == IntPtr.Zero)
                    { SleepWithCancel(1500); continue; }

                    if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(client, ClientGetMixFormatSlot))
                        (client, &formatPtr) != 0 || formatPtr == IntPtr.Zero)
                    { SleepWithCancel(1500); continue; }

                    var fmt = *(WaveFormatEx*)formatPtr;
                    bool isFloat = fmt.BitsPerSample == 32 && (fmt.FormatTag == 3 ||
                        (fmt.FormatTag == 0xFFFE && fmt.CbSize >= 22 && *(Guid*)((byte*)formatPtr + 24) == SubtypeIeeeFloat));
                    bool isPcm16 = fmt.BitsPerSample == 16 && (fmt.FormatTag == 1 ||
                        (fmt.FormatTag == 0xFFFE && fmt.CbSize >= 22 && *(Guid*)((byte*)formatPtr + 24) == SubtypePcm));
                    int channels = Math.Max(1, (int)fmt.Channels);
                    int sampleRate = Math.Max(8000, (int)fmt.SamplesPerSec);
                    int expectedAlign = channels * (fmt.BitsPerSample / 8);
                    bool formatSupported = (isFloat || isPcm16) && channels <= 16 && fmt.BlockAlign == expectedAlign;

                    // Prefer event-driven WASAPI loopback (zero busy-polling when silent);
                    // gracefully fall back to standard loopback if a virtual audio driver rejects EVENTCALLBACK.
                    // Lifetime note: audioEvent MUST outlive client Stop + Release so AudioSrv never signals a freed handle.
                    audioEvent = new EventWaitHandle(false, EventResetMode.AutoReset);
                    bool eventDriven = false;
                    int initHr = ((delegate* unmanaged[Stdcall]<IntPtr, int, uint, long, long, IntPtr, IntPtr, int>)Slot(client, ClientInitializeSlot))
                        (client, 0 /* SHARED */, AudclntStreamflagsLoopback | AudclntStreamflagsEventCallback, 400_000, 0, formatPtr, IntPtr.Zero);
                    if (initHr == 0)
                    {
                        IntPtr rawEvent = audioEvent.SafeWaitHandle.DangerousGetHandle();
                        if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Slot(client, ClientSetEventHandleSlot))(client, rawEvent) == 0)
                            eventDriven = true;
                    }
                    if (!eventDriven)
                    {
                        Marshal.Release(client);
                        client = IntPtr.Zero;
                        if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, IntPtr, IntPtr*, int>)Slot(device, DeviceActivateSlot))
                            (device, &iidClient, ClsctxAll, IntPtr.Zero, &client) != 0 || client == IntPtr.Zero)
                        { SleepWithCancel(1500); continue; }
                        initHr = ((delegate* unmanaged[Stdcall]<IntPtr, int, uint, long, long, IntPtr, IntPtr, int>)Slot(client, ClientInitializeSlot))
                            (client, 0 /* SHARED */, AudclntStreamflagsLoopback, 400_000, 0, formatPtr, IntPtr.Zero);
                        if (initHr != 0)
                        { SleepWithCancel(1500); continue; }
                    }

                    Guid iidCapture = IidAudioCaptureClient;
                    if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Slot(client, ClientGetServiceSlot))
                        (client, &iidCapture, &capture) != 0 || capture == IntPtr.Zero)
                    { SleepWithCancel(1500); continue; }

                    if (((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(client, ClientStartSlot))(client) != 0)
                    { SleepWithCancel(1500); continue; }
                    started = true;

                    WaitHandle[] waitHandles = { stopSignal, audioEvent };
                    long lastEndpointCheckTick = Environment.TickCount64;
                    while (running)
                    {
                        uint packetFrames = 0;
                        int nextHr = ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)Slot(capture, CaptureGetNextPacketSizeSlot))
                            (capture, &packetFrames);
                        if (nextHr != 0) break; // Device invalidated / unplugged -> re-init

                        if (packetFrames == 0)
                        {
                            bool stillDecaying = DecaySharedBands();
                            long nowCheck = Environment.TickCount64;
                            if (!stillDecaying && currentDeviceId != null && nowCheck - lastEndpointCheckTick >= 1500)
                            {
                                lastEndpointCheckTick = nowCheck;
                                if (HasDefaultEndpointChanged(enumerator, currentDeviceId))
                                    break;
                            }
                            if (eventDriven)
                            {
                                // Wakes in <1ms the moment playback starts; backs off to 600ms when completely silent.
                                int idx = WaitHandle.WaitAny(waitHandles, stillDecaying ? 40 : 600);
                                if (idx == 0) break;
                            }
                            else
                            {
                                if (stopSignal.WaitOne(stillDecaying ? 16 : 120)) break;
                            }
                            continue;
                        }

                        bool gotSignal = false;
                        int packetsDrained = 0;
                        while (packetFrames > 0 && running && packetsDrained++ < 32)
                        {
                            IntPtr dataPtr = IntPtr.Zero;
                            uint framesRead = 0, flags = 0;
                            ulong devPos = 0, qpcPos = 0;
                            int getHr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, uint*, uint*, ulong*, ulong*, int>)Slot(capture, CaptureGetBufferSlot))
                                (capture, &dataPtr, &framesRead, &flags, &devPos, &qpcPos);
                            if (getHr != 0) { packetFrames = 0; break; }
                            if (framesRead == 0)
                            {
                                ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Slot(capture, CaptureReleaseBufferSlot))(capture, 0);
                                break;
                            }

                            try
                            {
                                bool silent = (flags & AudclntBufferflagsSilent) != 0 || dataPtr == IntPtr.Zero;
                                if (!silent && framesRead > 0 && framesRead <= 65536 && formatSupported)
                                {
                                    float peak = 0;
                                    if (isFloat)
                                    {
                                        float* samples = (float*)dataPtr;
                                        for (uint f = 0; f < framesRead; f++)
                                        {
                                            float mono = 0;
                                            int baseIdx = (int)f * channels;
                                            for (int c = 0; c < channels; c++)
                                            {
                                                float s = samples[baseIdx + c];
                                                if (float.IsFinite(s)) mono += s;
                                            }
                                            mono /= channels;
                                            if (!float.IsFinite(mono)) mono = 0f;
                                            float abs = MathF.Abs(mono);
                                            if (abs > peak) peak = abs;
                                            ring[ringPos] = mono;
                                            ringPos = (ringPos + 1) & (FftSize - 1);
                                        }
                                    }
                                    else
                                    {
                                        short* samples = (short*)dataPtr;
                                        const float inv = 1f / 32768f;
                                        for (uint f = 0; f < framesRead; f++)
                                        {
                                            float mono = 0;
                                            int baseIdx = (int)f * channels;
                                            for (int c = 0; c < channels; c++) mono += samples[baseIdx + c] * inv;
                                            mono /= channels;
                                            float abs = MathF.Abs(mono);
                                            if (abs > peak) peak = abs;
                                            ring[ringPos] = mono;
                                            ringPos = (ringPos + 1) & (FftSize - 1);
                                        }
                                    }
                                    if (peak > 0.0025f) gotSignal = true;
                                }
                            }
                            finally
                            {
                                ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Slot(capture, CaptureReleaseBufferSlot))(capture, framesRead);
                            }

                            if (((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)Slot(capture, CaptureGetNextPacketSizeSlot))
                                (capture, &packetFrames) != 0)
                                break;
                        }

                        if (gotSignal)
                        {
                            Volatile.Write(ref lastActiveAudioTick, Environment.TickCount64);
                            ComputeFftBands(ring, ringPos, window, re, im, sampleRate, localBands);
                            PublishBands(localBands);
                            if (eventDriven)
                            {
                                if (WaitHandle.WaitAny(waitHandles, 50) == 0) break;
                            }
                            else if (stopSignal.WaitOne(14)) break;
                        }
                        else
                        {
                            bool stillDecaying = DecaySharedBands();
                            if (eventDriven)
                            {
                                if (WaitHandle.WaitAny(waitHandles, stillDecaying ? 40 : 600) == 0) break;
                            }
                            else if (stopSignal.WaitOne(stillDecaying ? 16 : 120)) break;
                        }
                    }
                }
                catch
                {
                    SleepWithCancel(1500);
                }
                finally
                {
                    if (started && client != IntPtr.Zero)
                        try { ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(client, ClientStopSlot))(client); } catch { }
                    if (formatPtr != IntPtr.Zero) CoTaskMemFree(formatPtr);
                    if (capture != IntPtr.Zero) Marshal.Release(capture);
                    if (client != IntPtr.Zero) Marshal.Release(client);
                    // Dispose audioEvent ONLY after IAudioClient is stopped and released.
                    try { audioEvent?.Dispose(); } catch { }
                    if (device != IntPtr.Zero) Marshal.Release(device);
                    if (enumerator != IntPtr.Zero) Marshal.Release(enumerator);
                }
            }
        }
        finally
        {
            if (coInit) CoUninitialize();
            try { stopSignal.Dispose(); } catch { }
        }
    }

    private void ComputeFftBands(float[] ring, int ringPos, double[] window, double[] re, double[] im, int sampleRate, float[] outBands)
    {
        for (int i = 0; i < FftSize; i++)
        {
            int src = (ringPos + i) & (FftSize - 1);
            re[i] = ring[src] * window[i];
            im[i] = 0;
        }
        FftInPlace(re, im);

        int half = FftSize / 2;
        double binHz = (double)sampleRate / FftSize;
        // Map 20 distinct logarithmic bands across 60 Hz .. 4800 Hz (active musical core across all genres)
        const double minFreq = 60.0;
        double maxFreq = Math.Min(4800.0, sampleRate * 0.40);
        double logRatio = Math.Log(maxFreq / minFreq);

        Span<double> rawBars = stackalloc double[BandCount];
        int prevBin = 0;

        for (int b = 0; b < BandCount; b++)
        {
            double f0 = minFreq * Math.Exp(logRatio * b / BandCount);
            double f1 = minFreq * Math.Exp(logRatio * (b + 1) / BandCount);
            int bin0 = Math.Clamp(Math.Max(prevBin + 1, (int)Math.Floor(f0 / binHz)), 1, half - 1);
            int bin1 = Math.Clamp((int)Math.Ceiling(f1 / binHz), bin0, half - 1);
            prevBin = bin0;

            double sumSq = 0;
            double peak = 0;
            int cnt = bin1 - bin0 + 1;
            for (int k = bin0; k <= bin1; k++)
            {
                double mag = Math.Sqrt(re[k] * re[k] + im[k] * im[k]) / (FftSize * 0.25);
                sumSq += mag * mag;
                if (mag > peak) peak = mag;
            }
            double rms = Math.Sqrt(sumSq / cnt);
            double energy = 0.65 * peak + 0.35 * rms;

            // True logarithmic dB scale + gentle +18 dB treble shelf neutralizes 30x linear bass-vs-treble ratio
            double t = b / (double)(BandCount - 1);
            double db = 20.0 * Math.Log10(Math.Max(energy, 1e-6)) + t * 18.0;

            // Per-band adaptive running mean in dB: adapts automatically to any system volume & song EQ
            if (!bandMeanInitialized)
            {
                bandMeanDb[b] = db;
            }
            else if (db > -72.0)
            {
                bandMeanDb[b] = bandMeanDb[b] * 0.96 + db * 0.04;
            }

            // Center a 12.5 dB dynamic window on each band's own running mean:
            // valleys (-5 dB) drop low, steady notes sit mid-height, beats/vocals/cymbals (+7 dB) punch to the top!
            if (!double.IsFinite(db) || !double.IsFinite(bandMeanDb[b]))
            {
                bandMeanDb[b] = -60.0;
                rawBars[b] = 0.0;
                continue;
            }
            double norm = (db - (bandMeanDb[b] - 5.0)) / 12.5;
            if (db < -72.0) norm = 0.0;
            else if (db < -58.0) norm *= (db + 72.0) / 14.0;

            double v = double.IsFinite(norm) ? Math.Pow(Math.Clamp(norm, 0.0, 1.0), 1.45) : 0.0;
            rawBars[b] = double.IsFinite(v) ? v : 0.0;
        }
        bandMeanInitialized = true;

        // Subtle spatial smoothing (76% self + 12% each neighbor) for organic undulating waves across all 20 bars
        for (int b = 0; b < BandCount; b++)
        {
            double prev = b > 0 ? rawBars[b - 1] : rawBars[b];
            double next = b < BandCount - 1 ? rawBars[b + 1] : rawBars[b];
            double smooth = rawBars[b] * 0.76 + (prev + next) * 0.12;
            outBands[b] = double.IsFinite(smooth) ? (float)Math.Clamp(smooth, 0.0, 1.0) : 0f;
        }
    }

    private void PublishBands(float[] bands)
    {
        float low = 0, mid = 0, high = 0;
        for (int i = 0; i < 6; i++) low += float.IsFinite(bands[i]) ? bands[i] : 0f;
        for (int i = 6; i < 13; i++) mid += float.IsFinite(bands[i]) ? bands[i] : 0f;
        for (int i = 13; i < BandCount; i++) high += float.IsFinite(bands[i]) ? bands[i] : 0f;
        low /= 6f; mid /= 7f; high /= 7f;

        lock (bandGate)
        {
            for (int i = 0; i < BandCount; i++)
            {
                float sample = float.IsFinite(bands[i]) ? Math.Clamp(bands[i], 0f, 1f) : 0f;
                float prev = float.IsFinite(sharedBands[i]) ? sharedBands[i] : 0f;
                float alpha = sample > prev ? 0.68f : 0.34f;
                sharedBands[i] = prev * (1f - alpha) + sample * alpha;
            }
            sharedLow = (float.IsFinite(sharedLow) ? sharedLow : 0f) * 0.50f + low * 0.50f;
            sharedMid = (float.IsFinite(sharedMid) ? sharedMid : 0f) * 0.55f + mid * 0.45f;
            sharedHigh = (float.IsFinite(sharedHigh) ? sharedHigh : 0f) * 0.55f + high * 0.45f;
        }
    }

    private bool DecaySharedBands()
    {
        bool anyNonZero = false;
        lock (bandGate)
        {
            for (int i = 0; i < BandCount; i++)
            {
                float v = float.IsFinite(sharedBands[i]) ? sharedBands[i] * 0.86f : 0f;
                if (v < 0.002f) v = 0f;
                else anyNonZero = true;
                sharedBands[i] = v;
            }
            sharedLow = !float.IsFinite(sharedLow) || sharedLow * 0.86f < 0.002f ? 0f : sharedLow * 0.86f;
            sharedMid = !float.IsFinite(sharedMid) || sharedMid * 0.86f < 0.002f ? 0f : sharedMid * 0.86f;
            sharedHigh = !float.IsFinite(sharedHigh) || sharedHigh * 0.86f < 0.002f ? 0f : sharedHigh * 0.86f;
        }
        return anyNonZero;
    }

    private static string? TryGetDeviceId(IntPtr device)
    {
        if (device == IntPtr.Zero) return null;
        IntPtr idPtr = IntPtr.Zero;
        try
        {
            if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(device, DeviceGetIdSlot))(device, &idPtr) != 0 || idPtr == IntPtr.Zero)
                return null;
            return Marshal.PtrToStringUni(idPtr);
        }
        catch { return null; }
        finally
        {
            if (idPtr != IntPtr.Zero) CoTaskMemFree(idPtr);
        }
    }

    private static bool HasDefaultEndpointChanged(IntPtr enumerator, string activeDeviceId)
    {
        if (enumerator == IntPtr.Zero) return false;
        IntPtr curDevice = IntPtr.Zero;
        try
        {
            if (((delegate* unmanaged[Stdcall]<IntPtr, int, int, IntPtr*, int>)Slot(enumerator, EnumGetDefaultEndpointSlot))
                (enumerator, 0, 0, &curDevice) != 0 || curDevice == IntPtr.Zero)
                return false;
            string? id = TryGetDeviceId(curDevice);
            return id != null && !string.Equals(id, activeDeviceId, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
        finally
        {
            if (curDevice != IntPtr.Zero) Marshal.Release(curDevice);
        }
    }

    private static void FftInPlace(double[] re, double[] im)
    {
        int n = re.Length;
        int j = 0;
        for (int i = 1; i < n; i++)
        {
            int bit = n >> 1;
            while ((j & bit) != 0) { j ^= bit; bit >>= 1; }
            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = -2.0 * Math.PI / len;
            double wLenRe = Math.Cos(ang), wLenIm = Math.Sin(ang);
            int half = len >> 1;
            for (int i = 0; i < n; i += len)
            {
                double wRe = 1.0, wIm = 0.0;
                for (int k = 0; k < half; k++)
                {
                    int u = i + k, v = u + half;
                    double tRe = re[v] * wRe - im[v] * wIm;
                    double tIm = re[v] * wIm + im[v] * wRe;
                    re[v] = re[u] - tRe; im[v] = im[u] - tIm;
                    re[u] += tRe; im[u] += tIm;
                    double nextRe = wRe * wLenRe - wIm * wLenIm;
                    wIm = wRe * wLenIm + wIm * wLenRe;
                    wRe = nextRe;
                }
            }
        }
    }

    private void SleepWithCancel(int totalMs)
    {
        if (!running || totalMs <= 0) return;
        try { stopSignal.WaitOne(totalMs); } catch (ObjectDisposedException) { }
    }

    private static IntPtr Slot(IntPtr instance, int slot) => ((IntPtr*)*(IntPtr*)instance)[slot];

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        running = false;
        bool hadWorker = worker != null;
        worker = null;
        // Wake CaptureLoop immediately; CaptureLoop disposes stopSignal in its finally when started.
        try { stopSignal.Set(); } catch (ObjectDisposedException) { }
        if (!hadWorker)
        {
            try { stopSignal.Dispose(); } catch { }
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WaveFormatEx
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSec;
        public uint AvgBytesPerSec;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort CbSize;
    }

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
    [DllImport("ole32.dll")] private static extern int CoCreateInstance(ref Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, ref Guid riid, out IntPtr ppv);
    [DllImport("ole32.dll")] private static extern void CoTaskMemFree(IntPtr pv);
}
