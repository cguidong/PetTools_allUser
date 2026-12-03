#nullable enable
using System;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using Windows.Graphics;

namespace OffWorkWidget.WinUI;

/// <summary>
/// Ultra-lightweight pure Win32 per-pixel-alpha layered overlay (WS_EX_LAYERED + WS_EX_TRANSPARENT)
/// that renders the real 3D Koi from Koi3DAquariumRenderer directly onto the desktop with ZERO
/// background box, ZERO border, ZERO drop shadow, and 100% mouse click-through.
///
/// Runs on its own dedicated native Win32 message/render thread so UpdateLayeredWindow,
/// 3D solo rasterization, and TOPMOST checks never touch or stall the shared WinUI UI thread
/// (e.g. while dragging SettingsWindow, ReminderPositionPreview, WelcomeGuideWindow, or sliders).
/// </summary>
internal sealed partial class Koi3DHungryFishWindow
{
    const int BufW = 240;
    const int BufH = 188;
    const string OverlayClassName = "YouPanHungryKoi3DOverlay";

    static readonly object ClassLock = new();
    static bool classRegistered;
    static IntPtr activeOverlayHandle;

    internal static IntPtr ActiveOverlayHandle => Volatile.Read(ref activeOverlayHandle);

    readonly object stateLock = new();
    readonly AutoResetEvent wakeEvent = new(false);
    readonly Thread overlayThread;

    // Cross-thread command state written by UI thread and consumed by overlay thread
    struct OverlayInput
    {
        public Koi3DHungryMode DesiredMode;
        public int Variant;
        public int TankFishIndex;
        public float FishGrowthScale;
        public RectInt32 WidgetRect;
        public bool LightTheme;
        public IKoi3DInteractionTank? Tank;
        public int TargetMoveFps;
        public bool HasInput;
    }

    OverlayInput pendingInput;
    bool suspendRequested;
    bool returnRequested;
    float pendingReturnDelaySec;
    bool uiDragging;
    bool wakeDisposed;
    volatile bool shutdown;
    volatile bool isReturningToTank;
    volatile bool isFollowActive;
    IntPtr sharedHwnd;

    // Worker-thread-exclusive Win32 & rendering resources
    IntPtr hwnd;
    IntPtr memDc;
    IntPtr dibBmp;
    IntPtr oldBmp;
    IntPtr dibBits;
    Koi3DAquariumRenderer? soloRenderer;
    volatile bool isShown;
    bool highResTimerActive;
    bool currentUiDragging;
    double returnLandedAtSec = -1;
    bool hasUploadedBitmap;
    int lastPresentedX = int.MinValue;
    int lastPresentedY = int.MinValue;
    double lastRasterSec = -1;
    double lastZCheckSec = -1;
    IntPtr lastObservedForeground;

    // 3D Koi animation state (worker-thread exclusive)
    float wagPhase;
    float curYaw;
    float curPitch;
    float curRoll;
    float curBend;

    // Zero-GC airborne splash droplets & rare-koi stardust trail particles (in overlay-local pixel coords)
    struct SplashDrop
    {
        public float X, Y, Vx, Vy, Radius, Age, Life;
        public bool GoldTint;
        public bool Active;
    }
    readonly SplashDrop[] drops = new SplashDrop[22];
    byte[]? edgeMask;

    readonly int formationSlot;
    internal bool IsVisuallyOut => isShown || isFollowActive || isReturningToTank;

    static float ComputeRenderedKoiScale(float fishGrowthScale, int widgetHeightPx)
        => Math.Clamp(Math.Clamp(fishGrowthScale, 0.30f, 1.65f) * (Math.Max(64, widgetHeightPx) / 292.3f), 0.28f, 1.38f);

    internal Koi3DHungryFishWindow(int formationSlot = 0)
    {
        this.formationSlot = Math.Clamp(formationSlot, 0, Koi3DHungerPolicy.MaxSimultaneousFollowFish - 1);
        lastTickSec = clock.Elapsed.TotalSeconds;
        overlayThread = new Thread(OverlayThreadMain)
        {
            Name = "YouPan.Koi3DHungryOverlay",
            Priority = ThreadPriority.BelowNormal,
            IsBackground = true
        };
        overlayThread.Start();
    }

    internal void SetUiDragging(bool dragging)
    {
        bool wake = false;
        lock (stateLock)
        {
            if (uiDragging != dragging)
            {
                uiDragging = dragging;
                wake = !shutdown;
            }
        }
        if (wake) SignalWake();
    }

    void SignalWake()
    {
        lock (stateLock)
        {
            if (wakeDisposed) return;
            try { wakeEvent.Set(); } catch (ObjectDisposedException) { }
        }
    }

    void OverlayThreadMain()
    {
        try
        {
            EnsureNativeOverlay();
            if (hwnd == IntPtr.Zero || dibBits == IntPtr.Zero || shutdown) return;
            soloRenderer = Koi3DAquariumRenderer.CreateSoloOverlayRenderer(BufW, BufH);

            double nextTickSec = clock.Elapsed.TotalSeconds;
            while (!shutdown)
            {
                PumpThreadMessages();
                if (shutdown) break;

                OverlayInput snap;
                bool doSuspend;
                bool doReturn;
                bool draggingNow;
                lock (stateLock)
                {
                    snap = pendingInput;
                    doSuspend = suspendRequested;
                    suspendRequested = false;
                    doReturn = returnRequested;
                    returnRequested = false;
                    if (doReturn) returnDelayRemaining = MathF.Max(returnDelayRemaining, pendingReturnDelaySec);
                    pendingReturnDelaySec = 0f;
                    draggingNow = uiDragging;
                }
                currentUiDragging = draggingNow;

                // A resume may already be queued. Reset the old movement before applying the new input.
                if (doSuspend) SuspendOnWorker();
                if (doReturn) BeginReturnToTankOnWorker();
                double tickStarted = clock.Elapsed.TotalSeconds;
                bool tickDue = snap.HasInput && (doSuspend || doReturn || !isShown || tickStarted >= nextTickSec);
                if (tickDue)
                    TickOnWorker(snap.DesiredMode, snap.Variant, snap.TankFishIndex, snap.FishGrowthScale, snap.WidgetRect, snap.LightTheme, snap.Tank);

                PumpThreadMessages();
                if (shutdown) break;

                uint waitMs;
                if (isShown)
                {
                    SetHighResTimer(true);
                    int moveFps = Math.Clamp(snap.TargetMoveFps > 0 ? snap.TargetMoveFps : 60, 30, 120);
                    // A Win32 message can wake the loop early. It must not speed up rendering or advance the deadline.
                    if (tickDue) nextTickSec = tickStarted + 1.0 / moveFps;
                    double remMs = (nextTickSec - clock.Elapsed.TotalSeconds) * 1000.0;
                    waitMs = remMs <= 1.0 ? 1u : (uint)Math.Min(33, Math.Floor(remMs));
                }
                else if (approachRequested || followLaunchRequested || isReturningToTank)
                {
                    SetHighResTimer(false);
                    nextTickSec = clock.Elapsed.TotalSeconds;
                    waitMs = 16u;
                }
                else
                {
                    SetHighResTimer(false);
                    nextTickSec = clock.Elapsed.TotalSeconds;
                    waitMs = snap.HasInput ? 180u : uint.MaxValue;
                }

                WaitForWakeOrMessage(waitMs);
            }
        }
        catch { }
        finally
        {
            SetHighResTimer(false);
            CleanupNativeResourcesOnWorker();
        }
    }

    void PumpThreadMessages()
    {
        while (PeekMessageW(out MSG msg, IntPtr.Zero, 0, 0, 1 /* PM_REMOVE */))
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
    }

    void WaitForWakeOrMessage(uint timeoutMs)
    {
        if (shutdown) return;
        IntPtr hEvent = wakeEvent.SafeWaitHandle.DangerousGetHandle();
        if (hEvent == IntPtr.Zero)
        {
            Thread.Sleep((int)Math.Min(timeoutMs, 50));
            return;
        }
        MsgWaitForMultipleObjects(1, ref hEvent, false, timeoutMs, 0x04FF /* QS_ALLINPUT */);
    }

    void SetHighResTimer(bool enable)
    {
        if (highResTimerActive == enable) return;
        highResTimerActive = enable;
        try
        {
            if (enable) timeBeginPeriod(1);
            else timeEndPeriod(1);
        }
        catch { }
    }

    void EnsureNativeOverlay()
    {
        IntPtr hInst = GetModuleHandleW(null);
        lock (ClassLock)
        {
            if (!classRegistered)
            {
                IntPtr user32 = GetModuleHandleW("user32.dll");
                IntPtr defProc = GetProcAddress(user32, "DefWindowProcW");
                var wc = new WNDCLASSEXW
                {
                    cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                    lpfnWndProc = defProc,
                    hInstance = hInst,
                    lpszClassName = OverlayClassName
                };
                RegisterClassExW(ref wc);
                classRegistered = true;
            }
        }

        const int WS_POPUP = unchecked((int)0x80000000);
        const int WS_EX_TOPMOST = 0x00000008;
        const int WS_EX_TRANSPARENT = 0x00000020;
        const int WS_EX_TOOLWINDOW = 0x00000080;
        const int WS_EX_LAYERED = 0x00080000;
        const int WS_EX_NOACTIVATE = 0x08000000;

        hwnd = CreateWindowExW(
            WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
            OverlayClassName,
            "",
            WS_POPUP,
            0, 0, BufW, BufH,
            IntPtr.Zero, IntPtr.Zero, hInst, IntPtr.Zero);

        if (hwnd == IntPtr.Zero) return;
        SyncCaptureExclusionOnWorker();

        memDc = CreateCompatibleDC(IntPtr.Zero);
        var bmi = new BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = BufW,
            biHeight = -BufH, // top-down DIB
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0 // BI_RGB
        };
        dibBmp = CreateDIBSection(memDc, ref bmi, 0, out dibBits, IntPtr.Zero, 0);
        if (dibBmp != IntPtr.Zero && dibBits != IntPtr.Zero)
        {
            oldBmp = SelectObject(memDc, dibBmp);
            Volatile.Write(ref sharedHwnd, hwnd);
            Volatile.Write(ref activeOverlayHandle, hwnd);
        }
        else
        {
            if (dibBmp != IntPtr.Zero) { DeleteObject(dibBmp); dibBmp = IntPtr.Zero; }
            if (memDc != IntPtr.Zero) { DeleteDC(memDc); memDc = IntPtr.Zero; }
            dibBits = IntPtr.Zero;
            DestroyWindow(hwnd);
            hwnd = IntPtr.Zero;
        }
    }

    void PresentFrame(int dstX, int dstY, int variant, float wagAmp, float swimEffort, float scale, bool lightTheme, float alpha)
    {
        var renderer = soloRenderer;
        if (renderer == null || hwnd == IntPtr.Zero || dibBits == IntPtr.Zero || shutdown) return;

        double now = clock.Elapsed.TotalSeconds;
        // During active SettingsWindow/aux drag, keep smooth 60-120Hz position tracking via zero-copy
        // SetWindowPos while pacing full 180KB GDI->DWM ULW_ALPHA bitmap commits to 30fps to avoid
        // layered-over-Acrylic DWM surface contention.
        double rasterInterval = currentUiDragging ? (1.0 / 30.0) : (1.0 / 60.0);
        SyncCaptureExclusionOnWorker();

        bool needPixels = !hasUploadedBitmap || (now - lastRasterSec) >= rasterInterval;
        bool posChanged = dstX != lastPresentedX || dstY != lastPresentedY;

        if (needPixels)
        {
            byte[] src = renderer.RenderTransparentSoloKoi(
                variant, wagPhase, wagAmp, curBend, swimEffort, curYaw, curPitch, curRoll, scale, lightTheme, alpha);
            SoftenSilhouetteEdges(src);
            RenderDropsOntoBuffer(src, lightTheme);
            Marshal.Copy(src, 0, dibBits, Math.Min(src.Length, BufW * BufH * 4));

            var ptDst = new POINT { X = dstX, Y = dstY };
            var ptSrc = new POINT { X = 0, Y = 0 };
            var sz = new SIZE { cx = BufW, cy = BufH };
            var blend = new BLENDFUNCTION
            {
                BlendOp = 0,             // AC_SRC_OVER
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = 1          // AC_SRC_ALPHA (premultiplied)
            };
            UpdateLayeredWindow(hwnd, IntPtr.Zero, ref ptDst, ref sz, memDc, ref ptSrc, 0, ref blend, 2 /* ULW_ALPHA */);
            hasUploadedBitmap = true;
            lastRasterSec = now;
            lastPresentedX = dstX;
            lastPresentedY = dstY;
        }
        else if (posChanged)
        {
            // Position-only move: relocates existing premultiplied DWM surface with zero GDI bitmap upload.
            SetWindowPos(hwnd, IntPtr.Zero, dstX, dstY, 0, 0, 0x0015 /* SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE */);
            lastPresentedX = dstX;
            lastPresentedY = dstY;
        }

        if (!isShown)
        {
            ShowWindow(hwnd, 4 /* SW_SHOWNOACTIVATE */);
            SetWindowPos(hwnd, new IntPtr(-1) /* HWND_TOPMOST */, dstX, dstY, BufW, BufH, 0x0010 | 0x0040 /* SWP_NOACTIVATE | SWP_SHOWWINDOW */);
            isShown = true;
        }
        KeepAboveActiveAppWindow(now);
    }

    bool IsBehindActiveAppWindow(IntPtr active)
    {
        if (shutdown || !isShown || hwnd == IntPtr.Zero) return false;
        if (active == IntPtr.Zero || active == hwnd) return false;
        GetWindowThreadProcessId(active, out uint processId);
        if (processId != (uint)Environment.ProcessId) return false;
        // TOPMOST is a band, not a permanent position: activating Settings can
        // move it ahead of an already visible fish in that same band.
        int inspected = 0;
        for (IntPtr above = GetWindow(hwnd, 3 /* GW_HWNDPREV */);
             above != IntPtr.Zero && inspected++ < 128; above = GetWindow(above, 3))
            if (above == active) return true;
        return false;
    }

    void KeepAboveActiveAppWindow(double now)
    {
        // Never reorder TOPMOST Z-stacking while the user is actively dragging SettingsWindow
        // or another app window/control, preventing DWM Acrylic Z-order contention.
        if (currentUiDragging || shutdown || !isShown || hwnd == IntPtr.Zero) return;
        IntPtr active = GetForegroundWindow();
        if (active == lastObservedForeground && now - lastZCheckSec < 0.35) return;
        lastObservedForeground = active;
        lastZCheckSec = now;
        if (!IsBehindActiveAppWindow(active)) return;
        SetWindowPos(hwnd, new IntPtr(-1) /* HWND_TOPMOST */, 0, 0, 0, 0,
            0x0013 /* SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE */);
    }

    void EmitSplashBurst(float cx, float cy, int count, bool upward, bool gold)
    {
        for (int i = 0; i < count; i++)
        {
            float vx = ((float)Random.Shared.NextDouble() - 0.5f) * 170f;
            float vy = upward
                ? -(95f + (float)Random.Shared.NextDouble() * 145f)
                : ((float)Random.Shared.NextDouble() - 0.5f) * 80f;
            float r = 1.9f + (float)Random.Shared.NextDouble() * 1.9f;
            float life = 0.42f + (float)Random.Shared.NextDouble() * 0.30f;
            EmitSingleDrop(cx + ((float)Random.Shared.NextDouble() - 0.5f) * 20f, cy, vx, vy, r, life, gold && (i % 3 == 0));
        }
    }

    void EmitSingleDrop(float x, float y, float vx, float vy, float radius, float life, bool goldTint)
    {
        for (int i = 0; i < drops.Length; i++)
        {
            if (!drops[i].Active)
            {
                drops[i] = new SplashDrop { X = x, Y = y, Vx = vx, Vy = vy, Radius = radius, Age = 0f, Life = life, GoldTint = goldTint, Active = true };
                return;
            }
        }
    }

    void StepDrops(float dt)
    {
        for (int i = 0; i < drops.Length; i++)
        {
            if (!drops[i].Active) continue;
            drops[i].Age += dt;
            if (drops[i].Age >= drops[i].Life) { drops[i].Active = false; continue; }
            drops[i].Vy += (drops[i].GoldTint ? 60f : 520f) * dt;
            drops[i].X += drops[i].Vx * dt;
            drops[i].Y += drops[i].Vy * dt;
        }
    }

    void RenderDropsOntoBuffer(byte[] bgra, bool lightTheme)
    {
        for (int i = 0; i < drops.Length; i++)
        {
            if (!drops[i].Active) continue;
            var d = drops[i];
            float fade = 1f - d.Age / d.Life;
            float alpha = fade * fade * (d.GoldTint ? 0.82f : 0.74f);
            int rPx = Math.Max(1, (int)MathF.Ceiling(d.Radius));
            int minX = Math.Max(0, (int)(d.X - rPx));
            int maxX = Math.Min(BufW - 1, (int)(d.X + rPx));
            int minY = Math.Max(0, (int)(d.Y - rPx));
            int maxY = Math.Min(BufH - 1, (int)(d.Y + rPx));
            float invR = 1f / MathF.Max(0.8f, d.Radius);
            byte cr = d.GoldTint ? (byte)255 : (lightTheme ? (byte)225 : (byte)205);
            byte cg = d.GoldTint ? (byte)228 : (lightTheme ? (byte)245 : (byte)242);
            byte cb = d.GoldTint ? (byte)135 : (byte)255;

            for (int y = minY; y <= maxY; y++)
            {
                float dy = (y - d.Y) * invR;
                int row = y * BufW;
                for (int x = minX; x <= maxX; x++)
                {
                    float dx = (x - d.X) * invR;
                    float dist2 = dx * dx + dy * dy;
                    if (dist2 >= 1f) continue;
                    // Glistening soft-edge droplet with bright specular core
                    float spec = MathF.Max(0f, 1f - ((dx + 0.3f) * (dx + 0.3f) + (dy + 0.3f) * (dy + 0.3f)) * 2.5f);
                    float pa = alpha * (1f - dist2) * (0.65f + spec * 0.55f);
                    int idx = (row + x) * 4;
                    float inv = 1f - pa;
                    byte pr = (byte)Math.Min(255, cr + (int)(spec * 35f));
                    byte pg = (byte)Math.Min(255, cg + (int)(spec * 25f));
                    byte pb = (byte)Math.Min(255, cb + (int)(spec * 15f));
                    bgra[idx + 0] = (byte)Math.Min(255, (int)(bgra[idx + 0] * inv + pb * pa));
                    bgra[idx + 1] = (byte)Math.Min(255, (int)(bgra[idx + 1] * inv + pg * pa));
                    bgra[idx + 2] = (byte)Math.Min(255, (int)(bgra[idx + 2] * inv + pr * pa));
                    int outA = (int)(bgra[idx + 3] * inv + 255f * pa + 0.5f);
                    bgra[idx + 3] = outA > 255 ? (byte)255 : (byte)outA;
                }
            }
        }
    }

    void SoftenSilhouetteEdges(byte[] bgra)
    {
        // Fast 1px boundary feathering on premultiplied BGRA so the 3D koi silhouette is anti-aliased on any wallpaper
        edgeMask ??= new byte[BufW * BufH];
        int stride = BufW * 4;
        for (int y = 1; y < BufH - 1; y++)
        {
            int row = y * BufW;
            int bRow = y * stride;
            for (int x = 1; x < BufW - 1; x++)
            {
                byte a = bgra[bRow + x * 4 + 3];
                if (a < 220) { edgeMask[row + x] = 0; continue; }
                bool border = bgra[bRow + (x - 1) * 4 + 3] == 0
                           || bgra[bRow + (x + 1) * 4 + 3] == 0
                           || bgra[bRow - stride + x * 4 + 3] == 0
                           || bgra[bRow + stride + x * 4 + 3] == 0;
                edgeMask[row + x] = border ? (byte)1 : (byte)0;
            }
        }
        for (int y = 1; y < BufH - 1; y++)
        {
            int row = y * BufW;
            int bRow = y * stride;
            for (int x = 1; x < BufW - 1; x++)
            {
                if (edgeMask[row + x] == 0) continue;
                int idx = bRow + x * 4;
                bgra[idx + 0] = (byte)((bgra[idx + 0] * 198) >> 8);
                bgra[idx + 1] = (byte)((bgra[idx + 1] * 198) >> 8);
                bgra[idx + 2] = (byte)((bgra[idx + 2] * 198) >> 8);
                bgra[idx + 3] = (byte)((bgra[idx + 3] * 198) >> 8);
            }
        }
    }

    internal void HideOverlay()
    {
        if (Thread.CurrentThread == overlayThread)
        {
            HideOverlayOnWorker();
            return;
        }
        IntPtr h = Volatile.Read(ref sharedHwnd);
        if (h != IntPtr.Zero) ShowWindowAsync(h, 0 /* SW_HIDE */);
    }

    bool excludeFromCaptureApplied;

    void SyncCaptureExclusionOnWorker()
    {
        if (hwnd == IntPtr.Zero) return;
        // On Windows 10 full-screen DXGI/GDI capture, MainWindow excludes itself via WDA_EXCLUDEFROMCAPTURE
        // (0x11) so the glass backdrop sees behind it. Exclude this floating koi overlay as well so DXGI/GDI
        // never bakes the leaping/returning koi into MainWindow's glass texture as a ghost afterimage.
        bool wantExclude = (ScreenCaptureExperiment.Enabled || ScreenCaptureExperiment.RemoteEnabled) &&
            OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041);
        if (wantExclude == excludeFromCaptureApplied) return;
        if (SetWindowDisplayAffinity(hwnd, wantExclude ? 0x11u : 0u))
            excludeFromCaptureApplied = wantExclude;
    }

    void HideOverlayOnWorker()
    {
        ClearSchoolSlotPosition();
        if (shutdown || !isShown || hwnd == IntPtr.Zero) return;
        ShowWindow(hwnd, 0 /* SW_HIDE */);
        isShown = false;
        hasUploadedBitmap = false;
        lastPresentedX = int.MinValue;
        lastPresentedY = int.MinValue;
        SetHighResTimer(false);
    }

    internal void Shutdown()
    {
        if (shutdown) return;
        shutdown = true;
        isReturningToTank = false;
        isFollowActive = false;
        IntPtr h = Volatile.Read(ref sharedHwnd);
        if (h != IntPtr.Zero) ShowWindowAsync(h, 0 /* SW_HIDE */);
        SignalWake();
    }

    void CleanupNativeResourcesOnWorker()
    {
        ClearSchoolSlotPosition();
        isShown = false;
        hasUploadedBitmap = false;
        excludeFromCaptureApplied = false;
        isReturningToTank = false;
        isFollowActive = false;
        IntPtr h = hwnd;
        hwnd = IntPtr.Zero;
        Volatile.Write(ref sharedHwnd, IntPtr.Zero);
        if (h != IntPtr.Zero)
        {
            Interlocked.CompareExchange(ref activeOverlayHandle, IntPtr.Zero, h);
            try { DestroyWindow(h); } catch { }
        }
        try
        {
            if (memDc != IntPtr.Zero)
            {
                if (oldBmp != IntPtr.Zero) SelectObject(memDc, oldBmp);
                DeleteDC(memDc);
            }
            if (dibBmp != IntPtr.Zero) DeleteObject(dibBmp);
        }
        catch { }
        oldBmp = IntPtr.Zero;
        dibBmp = IntPtr.Zero;
        memDc = IntPtr.Zero;
        dibBits = IntPtr.Zero;
        var renderer = soloRenderer;
        soloRenderer = null;
        try { renderer?.Dispose(); } catch { }
        lock (stateLock)
        {
            wakeDisposed = true;
            try { wakeEvent.Dispose(); } catch { }
        }
    }

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential)] struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    [StructLayout(LayoutKind.Sequential)]
    struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string? lpModuleName);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr hModule, string procName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowExW(
        int dwExStyle, string lpClassName, string lpWindowName, int dwStyle,
        int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT lpPoint);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(
        IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
        IntPtr hdcSrc, ref POINT pptSrc, uint crKey, ref BLENDFUNCTION pblend, uint dwFlags);
    [DllImport("user32.dll")] static extern bool PeekMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG lpMsg);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessageW(ref MSG lpMsg);
    [DllImport("user32.dll")] static extern uint MsgWaitForMultipleObjects(uint nCount, ref IntPtr pHandles, bool bWaitAll, uint dwMilliseconds, uint dwWakeMask);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr hObject);
    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint uPeriod);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint uPeriod);
}
