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
/// Created when hungry interaction is enabled and the configured hunger threshold is reached.
/// Destroyed when feeding succeeds or interaction is disabled; widget click-through does not disable it.
/// </summary>
internal sealed partial class Koi3DHungryFishWindow
{


    const int BufW = 240;
    const int BufH = 188;
    const string OverlayClassName = "YouPanHungryKoi3DOverlay";

    static readonly object ClassLock = new();
    static bool classRegistered;

    IntPtr hwnd;
    IntPtr memDc;
    IntPtr dibBmp;
    IntPtr oldBmp;
    IntPtr dibBits;
    Koi3DAquariumRenderer? soloRenderer;

    bool isShown;
    volatile bool shutdown;
    double returnLandedAtSec = -1;
    bool layerRaiseQueued;
    // 3D Koi animation state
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
    readonly SplashDrop[] workerDrops = new SplashDrop[22];
    readonly byte[] frameBufA = new byte[BufW * BufH * 4];
    readonly byte[] frameBufB = new byte[BufW * BufH * 4];
    readonly object soloRenderGate = new();
    byte[]? edgeMask;
    byte[]? readyFrame;
    byte[]? presentedFrame;
    bool useBufA = true;
    int renderInFlight;

    internal Koi3DHungryFishWindow()
    {
        EnsureNativeOverlay();
        soloRenderer = Koi3DAquariumRenderer.CreateSoloOverlayRenderer(BufW, BufH);
        lastTickSec = clock.Elapsed.TotalSeconds;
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
        if (dibBmp != IntPtr.Zero)
            oldBmp = SelectObject(memDc, dibBmp);
    }

    void PresentFrame(int dstX, int dstY, int variant, float wagAmp, float swimEffort, float scale, bool lightTheme, float alpha)
    {
        var renderer = soloRenderer;
        if (renderer == null || hwnd == IntPtr.Zero || dibBits == IntPtr.Zero || shutdown) return;

        byte[]? frameToPresent = Interlocked.Exchange(ref readyFrame, null);
        if (frameToPresent == null && presentedFrame == null)
        {
            // Render first frame synchronously so the overlay never flashes blank on initial show.
            lock (soloRenderGate)
            {
                if (shutdown || soloRenderer == null) return;
                byte[] src = soloRenderer.RenderTransparentSoloKoi(
                    variant, wagPhase, wagAmp, curBend, swimEffort, curYaw, curPitch, curRoll, scale, lightTheme, alpha);
                SoftenSilhouetteEdges(src);
                RenderDropsOntoBuffer(src, lightTheme);
                frameToPresent = frameBufA;
                Buffer.BlockCopy(src, 0, frameToPresent, 0, Math.Min(src.Length, frameToPresent.Length));
            }
        }
        else if (Interlocked.CompareExchange(ref renderInFlight, 1, 0) == 0)
        {
            float pWagPhase = wagPhase, pCurBend = curBend, pCurYaw = curYaw, pCurPitch = curPitch, pCurRoll = curRoll;
            Array.Copy(drops, workerDrops, drops.Length);
            byte[] targetBuf = useBufA ? frameBufB : frameBufA;
            useBufA = !useBufA;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    lock (soloRenderGate)
                    {
                        if (shutdown || soloRenderer == null) return;
                        byte[] src = soloRenderer.RenderTransparentSoloKoi(
                            variant, pWagPhase, wagAmp, pCurBend, swimEffort, pCurYaw, pCurPitch, pCurRoll, scale, lightTheme, alpha);
                        SoftenSilhouetteEdges(src);
                        RenderDropsOntoBuffer(src, lightTheme, workerDrops);
                        Buffer.BlockCopy(src, 0, targetBuf, 0, Math.Min(src.Length, targetBuf.Length));
                        Volatile.Write(ref readyFrame, targetBuf);
                    }
                }
                catch { }
                finally
                {
                    Interlocked.Exchange(ref renderInFlight, 0);
                }
            });
        }

        if (frameToPresent != null)
        {
            presentedFrame = frameToPresent;
            Marshal.Copy(frameToPresent, 0, dibBits, frameToPresent.Length);
        }
        else if (presentedFrame == null)
        {
            return;
        }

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
        if (!isShown)
        {
            ShowWindow(hwnd, 4 /* SW_SHOWNOACTIVATE */);
            SetWindowPos(hwnd, new IntPtr(-1) /* HWND_TOPMOST */, dstX, dstY, BufW, BufH, 0x0010 | 0x0040 /* SWP_NOACTIVATE | SWP_SHOWWINDOW */);
            isShown = true;
        }
        KeepAboveActiveAppWindow();
    }

    bool IsBehindActiveAppWindow()
    {
        if (shutdown || !isShown || hwnd == IntPtr.Zero) return false;
        IntPtr active = GetForegroundWindow();
        if (active == IntPtr.Zero || active == hwnd) return false;
        GetWindowThreadProcessId(active, out uint processId);
        if (processId != (uint)Environment.ProcessId) return false;
        // TOPMOST is a band, not a permanent position: activating Settings can
        // move it ahead of an already visible fish in that same band.
        int inspected = 0;
        // Other threads may reorder windows while this chain is traversed.
        // Bound the work even if the observed chain changes beneath us.
        for (IntPtr above = GetWindow(hwnd, 3 /* GW_HWNDPREV */);
             above != IntPtr.Zero && inspected++ < 128; above = GetWindow(above, 3))
            if (above == active) return true;
        return false;
    }

    void KeepAboveActiveAppWindow()
    {
        if (layerRaiseQueued || !IsBehindActiveAppWindow()) return;
        var queue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        if (queue == null) return;
        layerRaiseQueued = true;
        // Defer native stacking changes until the XAML render callback returns.
        // Recheck after dispatch: the overlay may have hidden or shut down, or
        // the user may have switched to another application in the meantime.
        if (!queue.TryEnqueue(() =>
        {
            layerRaiseQueued = false;
            if (!IsBehindActiveAppWindow()) return;
            SetWindowPos(hwnd, new IntPtr(-1) /* HWND_TOPMOST */, 0, 0, 0, 0,
                0x0013 /* SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE */);
        })) layerRaiseQueued = false;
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

    void RenderDropsOntoBuffer(byte[] bgra, bool lightTheme, SplashDrop[]? dropSource = null)
    {
        var list = dropSource ?? drops;
        for (int i = 0; i < list.Length; i++)
        {
            if (!list[i].Active) continue;
            var d = list[i];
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
        if (shutdown || !isShown || hwnd == IntPtr.Zero) return;
        ShowWindow(hwnd, 0 /* SW_HIDE */);
        isShown = false;
    }

    internal void Shutdown()
    {
        if (shutdown) return;
        shutdown = true;
        isShown = false;
        try
        {
            if (hwnd != IntPtr.Zero)
            {
                DestroyWindow(hwnd);
                hwnd = IntPtr.Zero;
            }
        }
        catch { }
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
        Koi3DAquariumRenderer? toDispose;
        lock (soloRenderGate)
        {
            toDispose = soloRenderer;
            soloRenderer = null;
        }
        if (toDispose != null)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { toDispose.Dispose(); } catch { }
            });
        }
    }

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential)] struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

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
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT lpPoint);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(
        IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
        IntPtr hdcSrc, ref POINT pptSrc, uint crKey, ref BLENDFUNCTION pblend, uint dwFlags);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr hObject);
}
