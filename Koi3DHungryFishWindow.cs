#nullable enable
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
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
internal sealed class Koi3DHungryFishWindow
{
    internal enum HungryMode { None, BreachJump, FollowCursor }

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
    bool shutdown;
    HungryMode mode = HungryMode.None;
    readonly Stopwatch clock = Stopwatch.StartNew();
    double lastTickSec;

    // 3D Koi animation state
    float wagPhase;
    float curYaw;
    float curPitch;
    float curRoll;
    float curBend;

    // Breach-jump (3h - 4h) synchronized tank -> air -> tank parabolic arc state
    double nextJumpAtSec;
    bool approachRequested;
    double jumpStartSec = -1;
    double jumpDurationSec = 1.08;
    float jumpStartX, jumpSpanX, jumpDirSign;
    bool jumpLandedNotified;

    // Follow-cursor (>= 4h) smooth 3D chase & playful idle-orbit state
    float followX, followY;
    float followVx, followVy;
    bool followInitialized;
    int followFacing = 1; // +1 right (yaw=0), -1 left (yaw=PI)
    int lastCursorX, lastCursorY;
    float cursorStillSec;
    float trailDropCooldown;

    // Zero-GC airborne splash droplets & rare-koi stardust trail particles (in overlay-local pixel coords)
    struct SplashDrop
    {
        public float X, Y, Vx, Vy, Radius, Age, Life;
        public bool GoldTint;
        public bool Active;
    }
    readonly SplashDrop[] drops = new SplashDrop[22];
    byte[]? edgeMask;

    internal Koi3DHungryFishWindow()
    {
        EnsureNativeOverlay();
        soloRenderer = Koi3DAquariumRenderer.CreateSoloOverlayRenderer(BufW, BufH);
        lastTickSec = clock.Elapsed.TotalSeconds;
        nextJumpAtSec = lastTickSec + 0.5;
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

    internal void Suspend()
    {
        // A canceled tank approach cannot produce a launch; request a fresh one after resuming.
        mode = HungryMode.None;
        approachRequested = false;
        jumpStartSec = -1;
        HideOverlay();
    }

    internal void Update(HungryMode desiredMode, int variant, float fishGrowthScale, RectInt32 widgetRect, bool lightTheme, Koi3DAquariumRenderer? tankRenderer)
    {
        if (shutdown || hwnd == IntPtr.Zero || dibBits == IntPtr.Zero || soloRenderer == null) return;
        double now = clock.Elapsed.TotalSeconds;
        float dt = (float)Math.Clamp(now - lastTickSec, 0.004, 0.05);
        lastTickSec = now;

        if (desiredMode == HungryMode.None)
        {
            Suspend();
            return;
        }

        if (mode != desiredMode)
        {
            // A longer threshold can return a following fish to the jump stage.
            if (mode == HungryMode.FollowCursor) tankRenderer?.SetHungryFishAway(false);
            mode = desiredMode;
            approachRequested = false;
            jumpStartSec = -1;
            if (mode == HungryMode.BreachJump)
            {
                nextJumpAtSec = now + 0.30;
            }
            else if (mode == HungryMode.FollowCursor)
            {
                tankRenderer?.CancelBreachApproach();
                followInitialized = false;
            }
        }

        if (mode == HungryMode.BreachJump)
            StepBreachJump(now, dt, variant, fishGrowthScale, widgetRect, lightTheme, tankRenderer);
        else if (mode == HungryMode.FollowCursor)
            StepFollowCursor(dt, variant, fishGrowthScale, widgetRect, lightTheme);
    }

    void StepBreachJump(double now, float dt, int variant, float fishGrowthScale, RectInt32 widgetRect, bool lightTheme, Koi3DAquariumRenderer? tankRenderer)
    {
        if (jumpStartSec < 0)
        {
            if (now < nextJumpAtSec)
            {
                HideOverlay();
                return;
            }
            if (tankRenderer != null)
            {
                if (!approachRequested)
                {
                    approachRequested = true;
                    tankRenderer.RequestBreachApproach();
                    HideOverlay();
                    return;
                }
                if (!tankRenderer.TryConsumeBreachLaunch(out float launchNormX, out float launchDirX))
                {
                    HideOverlay();
                    return;
                }
                approachRequested = false;
                jumpStartX = widgetRect.X + launchNormX * widgetRect.Width;
                jumpDirSign = launchDirX >= 0f ? 1f : -1f;
                float rawSpan = 72f + (float)Random.Shared.NextDouble() * 38f;
                float minX = widgetRect.X + widgetRect.Width * 0.16f;
                float maxX = widgetRect.X + widgetRect.Width * 0.84f;
                float targetEndX = Math.Clamp(jumpStartX + jumpDirSign * rawSpan, minX, maxX);
                jumpSpanX = targetEndX - jumpStartX;
                if (MathF.Abs(jumpSpanX) < 36f)
                {
                    jumpDirSign = -jumpDirSign;
                    jumpSpanX = Math.Clamp(jumpStartX + jumpDirSign * 64f, minX, maxX) - jumpStartX;
                }
            }
            else
            {
                jumpStartX = widgetRect.X + widgetRect.Width * 0.5f;
                jumpDirSign = Random.Shared.Next(2) == 0 ? 1f : -1f;
                jumpSpanX = jumpDirSign * 78f;
            }

            jumpStartSec = now;
            jumpDurationSec = 0.96 + Random.Shared.NextDouble() * 0.18;
            jumpLandedNotified = false;
            curYaw = jumpDirSign >= 0f ? 0f : MathF.PI;
            curPitch = 0.72f;
            curRoll = jumpDirSign >= 0f ? 0.12f : -0.12f;
            EmitSplashBurst(BufW * 0.5f, BufH * 0.56f, 9, upward: true, gold: variant is 4 or 5);
        }

        float t = (float)((now - jumpStartSec) / jumpDurationSec);
        if (t >= 1f)
        {
            if (!jumpLandedNotified)
            {
                jumpLandedNotified = true;
                float landNormX = Math.Clamp(((jumpStartX + jumpSpanX) - widgetRect.X) / Math.Max(1f, widgetRect.Width), 0.14f, 0.86f);
                tankRenderer?.CompleteBreachLanding(landNormX, jumpDirSign);
            }
            jumpStartSec = -1;
            nextJumpAtSec = now + 4.2 + Random.Shared.NextDouble() * 2.8;
            HideOverlay();
            return;
        }

        float arc = 4f * t * (1f - t);
        float peakHeight = Math.Clamp(widgetRect.Height * 0.42f, 52f, 86f);
        float cx = jumpStartX + jumpSpanX * t;
        float waterLineY = widgetRect.Y + 10f;
        float cy = waterLineY - arc * peakHeight;

        float targetPitch = (1f - 2f * t) * 0.76f;
        curPitch += (targetPitch - curPitch) * MathF.Min(1f, dt * 18f);
        curYaw = jumpDirSign >= 0f ? 0f : MathF.PI;
        curRoll = MathF.Sin(t * MathF.PI) * (jumpDirSign >= 0f ? 0.14f : -0.14f);
        curBend = MathF.Sin(t * MathF.PI * 2.2f) * 0.24f;
        wagPhase += dt * 19.0f;

        if (t >= 0.91f && !jumpLandedNotified)
        {
            jumpLandedNotified = true;
            EmitSplashBurst(BufW * 0.5f + jumpDirSign * 14f, BufH * 0.58f, 8, upward: true, gold: variant is 4 or 5);
            float landNormX = Math.Clamp(((jumpStartX + jumpSpanX) - widgetRect.X) / Math.Max(1f, widgetRect.Width), 0.14f, 0.86f);
            tankRenderer?.CompleteBreachLanding(landNormX, jumpDirSign);
        }
        StepDrops(dt);

        float alpha = t < 0.10f ? (t / 0.10f) : (t > 0.88f ? (1f - t) / 0.12f : 1f);
        float koiScale = Math.Clamp(Math.Clamp(fishGrowthScale, 0.42f, 1.65f) * (widgetRect.Height / 292.3f), 0.34f, 1.38f);
        PresentFrame(
            (int)MathF.Round(cx - BufW * 0.5f),
            (int)MathF.Round(cy - BufH * 0.5f),
            variant, wagAmp: 0.21f, swimEffort: 1.50f, scale: koiScale, lightTheme, alpha);
    }

    void StepFollowCursor(float dt, int variant, float fishGrowthScale, RectInt32 widgetRect, bool lightTheme)
    {
        if (!GetCursorPos(out POINT cur)) return;
        if (!followInitialized)
        {
            followInitialized = true;
            followX = widgetRect.X + widgetRect.Width * 0.5f;
            followY = widgetRect.Y + 12f;
            followVx = 0f;
            followVy = -140f;
            followFacing = cur.X >= followX ? 1 : -1;
            curYaw = followFacing > 0 ? 0f : MathF.PI;
            curPitch = 0f;
            curRoll = 0f;
        }

        // Swim gently to a trailing point ~54px behind the cursor so it never blocks clicking
        float dxCursor = cur.X - followX;
        float dyCursor = cur.Y - followY;
        float dist = MathF.Sqrt(dxCursor * dxCursor + dyCursor * dyCursor);

        if (Math.Abs(cur.X - lastCursorX) <= 5 && Math.Abs(cur.Y - lastCursorY) <= 5)
            cursorStillSec = MathF.Min(10f, cursorStillSec + dt);
        else
        {
            lastCursorX = cur.X; lastCursorY = cur.Y;
            cursorStillSec = 0f;
        }
        float trailDist = 54f;
        float targetX, targetY;
        if (cursorStillSec >= 1.4f && dist < 130f)
        {
            // Playful gentle figure-8 orbit beside the stationary cursor, peeking up as if asking for food
            float ang = (float)clock.Elapsed.TotalSeconds * 1.45f;
            targetX = cur.X + MathF.Cos(ang) * 58f;
            targetY = cur.Y + 16f + MathF.Sin(ang * 2f) * 18f;
        }
        else
        {
            targetX = dist > 1f ? cur.X - (dxCursor / dist) * trailDist : cur.X - followFacing * trailDist;
            targetY = dist > 1f ? cur.Y - (dyCursor / dist) * trailDist : cur.Y + 14f;
        }

        float tx = targetX - followX;
        float ty = targetY - followY;
        float desiredVx = Math.Clamp(tx * 4.4f, -680f, 680f);
        float desiredVy = Math.Clamp(ty * 4.4f, -680f, 680f);

        float lerpRate = MathF.Min(1f, dt * 6.8f);
        followVx += (desiredVx - followVx) * lerpRate;
        followVy += (desiredVy - followVy) * lerpRate;
        followX += followVx * dt;
        followY += followVy * dt;

        // Gentle vertical hovering bob when waiting beside the mouse
        float speed = MathF.Sqrt(followVx * followVx + followVy * followVy);
        float bobY = MathF.Sin((float)clock.Elapsed.TotalSeconds * 3.1f) * (speed < 45f ? 3.5f : 1.0f);

        if (followVx > 24f) followFacing = 1;
        else if (followVx < -24f) followFacing = -1;
        else if (MathF.Abs(dxCursor) > 22f) followFacing = dxCursor >= 0f ? 1 : -1;

        // Smooth 3D turnaround (sweeps nose naturally across +Z toward viewer so it feels genuinely 3D)
        float targetYaw = followFacing > 0 ? 0f : MathF.PI;
        float yawDiff = targetYaw - curYaw;
        curYaw += yawDiff * MathF.Min(1f, dt * 7.5f);

        // Pitch tilts nose up/down toward vertical swim velocity (screen +Y is down, world +Y is up)
        float targetPitch = (cursorStillSec >= 1.4f && dist < 130f)
            ? 0.20f
            : (speed > 18f
                ? Math.Clamp(-followVy / MathF.Max(140f, speed), -0.56f, 0.56f)
                : Math.Clamp(-dyCursor / 180f, -0.22f, 0.22f));
        trailDropCooldown -= dt;
        if (trailDropCooldown <= 0f && speed > 55f)
        {
            trailDropCooldown = 0.20f + (float)Random.Shared.NextDouble() * 0.16f;
            EmitSingleDrop(BufW * 0.5f - followFacing * 44f, BufH * 0.52f + ((float)Random.Shared.NextDouble() - 0.5f) * 14f,
                -followFacing * (18f + (float)Random.Shared.NextDouble() * 24f), -12f + (float)Random.Shared.NextDouble() * 28f,
                1.8f + (float)Random.Shared.NextDouble() * 1.3f, 0.55f, variant is 4 or 5);
        }
        StepDrops(dt);
        curPitch += (targetPitch - curPitch) * MathF.Min(1f, dt * 8.5f);

        // Subtle banking roll and body S-curve while turning
        float targetRoll = Math.Clamp(yawDiff * 0.22f + (-followVy / 900f) * followFacing, -0.30f, 0.30f);
        curRoll += (targetRoll - curRoll) * MathF.Min(1f, dt * 8f);
        float targetBend = Math.Clamp(-yawDiff * 0.26f, -0.34f, 0.34f);
        curBend += (targetBend - curBend) * MathF.Min(1f, dt * 9f);

        float effort = Math.Clamp(0.55f + speed / 260f, 0.55f, 1.85f);
        wagPhase += dt * (6.8f + MathF.Min(14f, speed * 0.036f));

        float koiScale = Math.Clamp(Math.Clamp(fishGrowthScale, 0.42f, 1.65f) * (widgetRect.Height / 292.3f), 0.34f, 1.38f);
        PresentFrame(
            (int)MathF.Round(followX - BufW * 0.5f),
            (int)MathF.Round(followY + bobY - BufH * 0.5f),
            variant,
            wagAmp: 0.14f + MathF.Min(0.09f, speed * 0.00022f),
            swimEffort: effort,
            scale: koiScale,
            lightTheme,
            alpha: 1f);
    }

    void PresentFrame(int dstX, int dstY, int variant, float wagAmp, float swimEffort, float scale, bool lightTheme, float alpha)
    {
        if (soloRenderer == null || hwnd == IntPtr.Zero || dibBits == IntPtr.Zero) return;
        byte[] bgra = soloRenderer.RenderTransparentSoloKoi(
            variant, wagPhase, wagAmp, curBend, swimEffort, curYaw, curPitch, curRoll, scale, lightTheme, alpha);
        SoftenSilhouetteEdges(bgra);
        RenderDropsOntoBuffer(bgra, lightTheme);
        Marshal.Copy(bgra, 0, dibBits, bgra.Length);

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
                if (dibBmp != IntPtr.Zero) DeleteObject(dibBmp);
                DeleteDC(memDc);
            }
        }
        catch { }
        oldBmp = IntPtr.Zero;
        dibBmp = IntPtr.Zero;
        memDc = IntPtr.Zero;
        dibBits = IntPtr.Zero;
        try { soloRenderer?.Dispose(); } catch { }
        soloRenderer = null;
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
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(
        IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
        IntPtr hdcSrc, ref POINT pptSrc, uint crKey, ref BLENDFUNCTION pblend, uint dwFlags);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr hObject);
}
