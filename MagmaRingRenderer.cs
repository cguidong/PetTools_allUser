#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using Microsoft.UI.Xaml.Media.Imaging;
using OffWorkWidget;
using Windows.Foundation;

namespace OffWorkWidget.WinUI;

// Zero-hitch triple-buffered off-UI-thread single-WriteableBitmap 3D Magma Asteroid Ring renderer (#13 炽岩陨环)
// Architecture matches #23 Koi3DShopEffect: 1 Image in XAML tree, background ThreadPool rasterizer, <0.1ms UI upload.
internal sealed class MagmaRingRenderer : IDisposable
{
    internal const int RenderWidth = 480;
    internal const int RenderHeight = 270;

    readonly WriteableBitmap bitmap;
    readonly Stream pixelStream;
    byte[] buffer;     // Active worker render buffer (owned exclusively by worker while renderInFlight == 1)
    byte[] readyBuf;   // Latest completed frame awaiting UI swap
    byte[] uiBuf;      // Owned exclusively by UI thread during WriteableBitmap upload
    readonly object swapGate = new();
    bool hasReadyFrame;
    int renderInFlight;

    readonly object configGate = new();
    EffectParameters pendingConfigParams;
    bool pendingConfigLight;
    bool hasPendingConfig;
    double accumulatedDt;

    sealed class ProjRockComparer : IComparer<ProjRock>
    {
        internal static readonly ProjRockComparer Instance = new();
        public int Compare(ProjRock a, ProjRock b) => a.Z.CompareTo(b.Z);
    }

    struct Rock
    {
        public double Ang, BaseRad, RadOff, RadVel, YOff, YDisp, YVel, BaseSpd, Boost, Glow, Sz, Spin, SpinSpd, Tw;
        public int Tier; // 2=large boulder, 1=medium pebble, 0=ember/ash dust
        public bool HasRestCrack, EmberDust;
        public int VertCount;
        public float[] ShapeX, ShapeY;
        public float C0x, C0y, Cmx, Cmy, C1x, C1y; // Unique per-rock internal volcanic crack
    }

    struct ProjRock
    {
        public int Index;
        public float X, Y, Px, Py, Z, Persp, OrbSpd;
    }

    struct Spark
    {
        public float X, Y, Vx, Vy, Life, Sz;
        public bool Hot;
    }

    Rock[] rocks = Array.Empty<Rock>();
    ProjRock[] proj = Array.Empty<ProjRock>();
    readonly Spark[] sparks = new Spark[48];
    double tiltX = 0.30, tiltZ = -0.16, globalBoost;
    bool lightTheme;
    int configuredCount;
    double configuredSize;
    volatile bool disposed;

    internal WriteableBitmap Bitmap => bitmap;

    internal MagmaRingRenderer(EffectParameters parameters, bool light)
    {
        bitmap = new WriteableBitmap(RenderWidth, RenderHeight);
        pixelStream = bitmap.PixelBuffer.AsStream();
        int byteLen = RenderWidth * RenderHeight * 4;
        buffer = new byte[byteLen];
        readyBuf = new byte[byteLen];
        uiBuf = new byte[byteLen];
        lightTheme = light;
        RebuildRocks(parameters);
    }

    internal void UpdateConfig(EffectParameters parameters, bool light)
    {
        lock (configGate)
        {
            pendingConfigParams = parameters;
            pendingConfigLight = light;
            hasPendingConfig = true;
        }
    }

    internal void TryPresentOnUiThread()
    {
        if (disposed) return;
        bool present = false;
        lock (swapGate)
        {
            if (hasReadyFrame)
            {
                (uiBuf, readyBuf) = (readyBuf, uiBuf);
                hasReadyFrame = false;
                present = true;
            }
        }
        if (!present) return;
        pixelStream.Position = 0;
        pixelStream.Write(uiBuf, 0, uiBuf.Length);
        bitmap.Invalidate();
    }

    void RebuildRocks(EffectParameters parameters)
    {
        configuredCount = parameters.Count;
        configuredSize = parameters.Size;
        var rng = Random.Shared;
        int total = Math.Clamp(parameters.Count * 4 + 12, 64, 132);
        int largeCount = Math.Max(18, total / 5);
        int medCount = Math.Max(28, total * 7 / 20);
        double sizeScale = parameters.Size;

        rocks = new Rock[total];
        proj = new ProjRock[total];
        tiltX = 0.30;
        tiltZ = -0.16;
        globalBoost = 0;

        for (int i = 0; i < total; i++)
        {
            int tier = i < largeCount ? 2 : (i < largeCount + medCount ? 1 : 0);
            double gauss = (rng.NextDouble() + rng.NextDouble() + rng.NextDouble()) / 3.0 - 0.5;
            double baseRadNorm = 0.340 + gauss * 0.13;
            double yOffNorm = ((rng.NextDouble() + rng.NextDouble()) * 0.5 - 0.5) * (tier == 2 ? 0.095 : 0.125);
            // Scale rock sizes to 480x270 canvas (~1.42x desktop DIPs)
            double sz = (tier == 2 ? (6.2 + rng.NextDouble() * 3.8) : (tier == 1 ? (2.9 + rng.NextDouble() * 2.1) : (1.3 + rng.NextDouble() * 1.4))) * sizeScale;

            int verts = tier == 2 ? 7 : (tier == 1 ? 5 : 0);
            var sx = verts > 0 ? new float[verts] : Array.Empty<float>();
            var sy = verts > 0 ? new float[verts] : Array.Empty<float>();
            for (int k = 0; k < verts; k++)
            {
                double a = (k / (double)verts) * Math.PI * 2.0;
                double rv = 0.62 + rng.NextDouble() * 0.40;
                sx[k] = (float)(Math.Cos(a) * rv);
                sy[k] = (float)(Math.Sin(a) * rv);
            }

            double a0 = rng.NextDouble() * Math.PI * 2.0;
            double a1 = a0 + Math.PI * (0.65 + rng.NextDouble() * 0.7);
            rocks[i] = new Rock
            {
                Ang = rng.NextDouble() * Math.PI * 2.0,
                BaseRad = baseRadNorm,
                YOff = yOffNorm,
                BaseSpd = (0.14 + (0.48 - baseRadNorm) * 0.52) * (0.85 + rng.NextDouble() * 0.3),
                Sz = sz,
                Tier = tier,
                Spin = rng.NextDouble() * Math.PI * 2.0,
                SpinSpd = (rng.NextDouble() - 0.5) * 1.4,
                HasRestCrack = (tier == 2 && rng.NextDouble() < 0.85) || (tier == 1 && rng.NextDouble() < 0.38),
                EmberDust = rng.NextDouble() < 0.58,
                Tw = rng.NextDouble() * Math.PI * 2.0,
                VertCount = verts,
                ShapeX = sx,
                ShapeY = sy,
                C0x = (float)(Math.Cos(a0) * 0.46),
                C0y = (float)(Math.Sin(a0) * 0.46),
                Cmx = (float)((rng.NextDouble() - 0.5) * 0.30),
                Cmy = (float)((rng.NextDouble() - 0.5) * 0.30),
                C1x = (float)(Math.Cos(a1) * 0.44),
                C1y = (float)(Math.Sin(a1) * 0.44)
            };
        }

        Array.Clear(sparks, 0, sparks.Length);
    }

    static void Project3D(double ang, double rad, double y0, double sinX, double cosX, double sinZ, double cosZ, double cx, double cy, out float sx, out float sy, out float z, out float persp)
    {
        double x0 = Math.Cos(ang) * rad;
        double z0 = Math.Sin(ang) * rad;
        double y1 = y0 * cosX + z0 * sinX;
        double z1 = -y0 * sinX + z0 * cosX;
        double x2 = x0 * cosZ - y1 * sinZ;
        double y2 = x0 * sinZ + y1 * cosZ;
        double p = 620.0 / Math.Max(180.0, 620.0 - z1);
        sx = (float)(cx + x2 * p);
        sy = (float)(cy + y2 * p);
        z = (float)z1;
        persp = (float)p;
    }

    internal void StepAndPresent(double now, double dt, double widgetW, double widgetH, double speed, double opacity, Point pointer, bool inside, bool allowPresent = true)
    {
        if (disposed) return;
        if (allowPresent) TryPresentOnUiThread();

        accumulatedDt = Math.Min(0.05, accumulatedDt + dt);
        if (Interlocked.CompareExchange(ref renderInFlight, 1, 0) != 0)
            return;

        double stepDt = accumulatedDt;
        accumulatedDt = 0;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                if (disposed) return;
                StepAndRasterizeWorker(now, stepDt, widgetW, widgetH, speed, opacity, pointer, inside);
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref renderInFlight, 0);
            }
        });
    }

    void StepAndRasterizeWorker(double now, double dt, double widgetW, double widgetH, double speed, double opacity, Point pointer, bool inside)
    {
        if (disposed) return;
        bool applyCfg = false;
        EffectParameters cfgParams = default;
        bool cfgLight = false;
        lock (configGate)
        {
            if (hasPendingConfig)
            {
                hasPendingConfig = false;
                applyCfg = true;
                cfgParams = pendingConfigParams;
                cfgLight = pendingConfigLight;
            }
        }
        if (applyCfg)
        {
            lightTheme = cfgLight;
            if (cfgParams.Count != configuredCount || Math.Abs(cfgParams.Size - configuredSize) > 0.001)
                RebuildRocks(cfgParams);
        }

        const int W = RenderWidth;
        const int H = RenderHeight;
        double cx = W * 0.5, cy = H * 0.46;
        double mx = inside ? (pointer.X / Math.Max(1, widgetW)) * W : cx;
        double my = inside ? (pointer.Y / Math.Max(1, widgetH)) * H : cy;

        double targetX = inside ? 0.20 + (my / H) * 0.22 : 0.30 + Math.Sin(now * 0.5) * 0.03;
        double targetZ = inside ? ((mx / W) - 0.5) * 0.22 - 0.12 : -0.16 + Math.Cos(now * 0.4) * 0.025;
        tiltX += (targetX - tiltX) * Math.Min(1, dt * 4.5);
        tiltZ += (targetZ - tiltZ) * Math.Min(1, dt * 4.5);
        globalBoost *= Math.Pow(0.30, dt);

        double sinX = Math.Sin(tiltX), cosX = Math.Cos(tiltX);
        double sinZ = Math.Sin(tiltZ), cosZ = Math.Cos(tiltZ);
        double touchR = 58.0;
        double touchRSq = touchR * touchR;
        double touchedSum = 0;
        double boostDecay = Math.Pow(0.25, dt);
        double glowDecay = Math.Pow(0.22, dt);
        var rng = Random.Shared;

        for (int i = 0; i < rocks.Length; i++)
        {
            ref var rk = ref rocks[i];
            double orbSpd = rk.BaseSpd * speed * (1.0 + globalBoost * 2.2 + rk.Boost * 3.4);
            rk.Ang += orbSpd * dt;
            rk.Spin += rk.SpinSpd * speed * (1.0 + rk.Boost * 2.2 + globalBoost) * dt;

            // Elastic gravity scatter & snap-back
            rk.RadVel += (-rk.RadOff * 18.0 - rk.RadVel * 3.9) * dt;
            rk.RadOff += rk.RadVel * dt;
            rk.YVel += (-rk.YDisp * 18.0 - rk.YVel * 3.9) * dt;
            rk.YDisp += rk.YVel * dt;

            double curRad = rk.BaseRad * W + rk.RadOff;
            double curY = rk.YOff * H + rk.YDisp;
            Project3D(rk.Ang, curRad, curY, sinX, cosX, sinZ, cosZ, cx, cy, out float sx, out float sy, out float z, out float persp);

            double streakAng = rk.Ang - Math.Min(0.22, orbSpd * 0.046);
            Project3D(streakAng, curRad, curY, sinX, cosX, sinZ, cosZ, cx, cy, out float px, out float py, out _, out _);

            if (inside)
            {
                double dx = sx - mx, dy = sy - my;
                double dSq = dx * dx + dy * dy;
                if (dSq < touchRSq)
                {
                    double f = 1.0 - Math.Sqrt(dSq) / touchR;
                    double dt60 = Math.Min(2.0, dt * 60.0);
                    rk.Boost = Math.Min(3.6, rk.Boost + f * 9.5 * dt + 0.35 * f * dt60);
                    rk.Glow = Math.Min(1.0, rk.Glow + f * 0.68 * dt60);
                    touchedSum += f;
                    if (f > 0.28)
                    {
                        rk.RadVel += f * 92.0 * dt + (rng.NextDouble() - 0.28) * 11.0 * dt60;
                        rk.YVel += (rng.NextDouble() - 0.5) * 60.0 * f * dt60;
                        if (rng.NextDouble() < Math.Min(0.85, 0.34 * dt60)) SpawnSpark(sx, sy);
                    }
                }
            }

            rk.Boost *= boostDecay;
            rk.Glow *= glowDecay;

            proj[i] = new ProjRock { Index = i, X = sx, Y = sy, Px = px, Py = py, Z = z, Persp = persp, OrbSpd = (float)orbSpd };
        }

        if (touchedSum > 0.14)
            globalBoost = Math.Min(3.5, globalBoost + Math.Min(1.5, touchedSum) * 2.8 * dt);

        // True back-to-front 3D Z-depth sort (zero allocations)
        Array.Sort(proj, ProjRockComparer.Instance);

        // Clear transparent BGRA framebuffer (~0.03ms)
        Array.Clear(buffer, 0, buffer.Length);

        bool light = lightTheme;
        float restBase = light ? 0.74f : 0.62f;

        // Scratch rotated vertices (max 7)
        Span<float> vx = stackalloc float[8];
        Span<float> vy = stackalloc float[8];

        for (int p = 0; p < proj.Length; p++)
        {
            var pr = proj[p];
            ref readonly var rk = ref rocks[pr.Index];
            float depth = Math.Clamp((pr.Z + 200f) / 400f, 0f, 1f);
            float r = (float)(rk.Sz * pr.Persp * (0.78f + depth * 0.35f));
            float alpha = Math.Clamp((float)(((light ? 0.45f : 0.48f) + depth * (light ? 0.53f : 0.50f)) * opacity), 0f, 1f);
            float hot = (float)Math.Min(1.0, rk.Glow * 0.85 + globalBoost * 0.16);

            // 1) Silky tapered gradient ember trail when accelerated
            if ((globalBoost > 0.42 || rk.Boost > 0.42) && (rk.Tier >= 1 || rk.EmberDust))
            {
                float sa = (float)(Math.Min(0.46, globalBoost * 0.09 + rk.Boost * 0.18) * (0.35 + depth * 0.65) * opacity);
                if (sa > 0.02f)
                {
                    byte tr = light ? (byte)217 : (byte)249;
                    byte tg = light ? (byte)78 : (byte)115;
                    byte tb = light ? (byte)14 : (byte)22;
                    DrawTaperedLine(pr.Px, pr.Py, pr.X, pr.Y, Math.Min(2.2f, Math.Max(0.9f, r * 0.24f)), tr, tg, tb, sa);
                }
            }

            if (rk.Tier == 0 || rk.VertCount < 3)
            {
                // Anti-aliased glowing ember or volcanic ash dust
                byte dr, dg, db;
                if (rk.EmberDust)
                {
                    dr = light ? (byte)249 : (byte)251;
                    dg = light ? (byte)98 : (byte)146;
                    db = light ? (byte)18 : (byte)60;
                }
                else
                {
                    dr = light ? (byte)217 : (byte)195;
                    dg = light ? (byte)119 : (byte)192;
                    db = light ? (byte)6 : (byte)196;
                }
                DrawDisc(pr.X, pr.Y, r, dr, dg, db, alpha * (rk.EmberDust ? 0.95f : 0.72f));
                continue;
            }

            // 2) Rotate polygon vertices
            float cs = (float)Math.Cos(rk.Spin);
            float sn = (float)Math.Sin(rk.Spin);
            int vc = rk.VertCount;
            float minX = pr.X, maxX = pr.X, minY = pr.Y, maxY = pr.Y;
            for (int k = 0; k < vc; k++)
            {
                float lx = rk.ShapeX[k] * r;
                float ly = rk.ShapeY[k] * r;
                float rx = pr.X + lx * cs - ly * sn;
                float ry = pr.Y + lx * sn + ly * cs;
                vx[k] = rx; vy[k] = ry;
                if (rx < minX) minX = rx; if (rx > maxX) maxX = rx;
                if (ry < minY) minY = ry; if (ry > maxY) maxY = ry;
            }

            // Compute crack pulse & rotated crack endpoints (strictly clipped inside rock polygon!)
            float crackPulse = Math.Min(1f, (rk.HasRestCrack ? (restBase + 0.24f * (float)Math.Sin(now * 2.4 + rk.Tw)) : 0f) + hot * 0.65f);
            bool drawCrack = crackPulse > 0.08f;
            float c0x = 0, c0y = 0, cmx = 0, cmy = 0, c1x = 0, c1y = 0;
            if (drawCrack)
            {
                c0x = pr.X + (rk.C0x * r * cs - rk.C0y * r * sn);
                c0y = pr.Y + (rk.C0x * r * sn + rk.C0y * r * cs);
                cmx = pr.X + (rk.Cmx * r * cs - rk.Cmy * r * sn);
                cmy = pr.Y + (rk.Cmx * r * sn + rk.Cmy * r * cs);
                c1x = pr.X + (rk.C1x * r * cs - rk.C1y * r * sn);
                c1y = pr.Y + (rk.C1x * r * sn + rk.C1y * r * cs);
            }

            // Rasterize shaded 3D rock + internal clipped volcanic crack + soft magma glow
            DrawVolcanicRock(vx[..vc], vy[..vc], minX, maxX, minY, maxY, pr.X, pr.Y, r, alpha, hot, light,
                drawCrack, crackPulse, rk.Tier == 2, c0x, c0y, cmx, cmy, c1x, c1y);
        }

        // 3) Update & draw flying volcanic ember sparks
        float drag = (float)Math.Pow(0.95, dt * 60.0);
        for (int i = 0; i < sparks.Length; i++)
        {
            ref var sp = ref sparks[i];
            if (sp.Life <= 0f) continue;
            sp.X += sp.Vx * (float)(dt * 60.0);
            sp.Y += sp.Vy * (float)(dt * 60.0);
            sp.Vx *= drag;
            sp.Vy *= drag;
            sp.Life -= (float)(dt * 2.35);
            if (sp.Life <= 0f) { sp.Life = 0f; continue; }

            float sr = sp.Sz * (0.5f + sp.Life * 0.6f);
            float sa = Math.Clamp(sp.Life * (float)opacity, 0f, 1f);
            byte cr = sp.Hot ? (light ? (byte)234 : (byte)254) : (light ? (byte)194 : (byte)249);
            byte cg = sp.Hot ? (light ? (byte)88 : (byte)215) : (light ? (byte)65 : (byte)115);
            byte cb = sp.Hot ? (light ? (byte)12 : (byte)170) : (light ? (byte)12 : (byte)22);
            DrawDisc(sp.X, sp.Y, sr, cr, cg, cb, sa);
        }

        // Publish completed framebuffer to UI thread via lock-free-style triple-buffer swap
        if (disposed) return;
        lock (swapGate)
        {
            (buffer, readyBuf) = (readyBuf, buffer);
            hasReadyFrame = true;
        }
    }

    void SpawnSpark(float x, float y)
    {
        var rng = Random.Shared;
        for (int i = 0; i < sparks.Length; i++)
        {
            if (sparks[i].Life > 0f) continue;
            sparks[i] = new Spark
            {
                X = x,
                Y = y,
                Vx = (float)((rng.NextDouble() - 0.5) * 3.6),
                Vy = (float)((rng.NextDouble() - 0.5) * 3.6),
                Life = (float)(0.85 + rng.NextDouble() * 0.25),
                Sz = (float)(1.3 + rng.NextDouble() * 1.4),
                Hot = rng.NextDouble() < 0.55
            };
            break;
        }
    }

    void BlendPixel(int idx, byte r, byte g, byte b, float a)
    {
        if (a <= 0.002f) return;
        if (a > 1f) a = 1f;
        float invA = 1f - a;
        // Premultiplied BGRA8 source-over compositing
        float sb = b * a, sg = g * a, sr = r * a;
        float db = buffer[idx], dg = buffer[idx + 1], dr = buffer[idx + 2], da = buffer[idx + 3] / 255f;
        buffer[idx] = (byte)Math.Clamp(sb + db * invA, 0f, 255f);
        buffer[idx + 1] = (byte)Math.Clamp(sg + dg * invA, 0f, 255f);
        buffer[idx + 2] = (byte)Math.Clamp(sr + dr * invA, 0f, 255f);
        buffer[idx + 3] = (byte)Math.Clamp((a + da * invA) * 255f, 0f, 255f);
    }

    void DrawDisc(float cx, float cy, float radius, byte r, byte g, byte b, float alpha)
    {
        int x0 = Math.Max(0, (int)Math.Floor(cx - radius - 1f));
        int x1 = Math.Min(RenderWidth - 1, (int)Math.Ceiling(cx + radius + 1f));
        int y0 = Math.Max(0, (int)Math.Floor(cy - radius - 1f));
        int y1 = Math.Min(RenderHeight - 1, (int)Math.Ceiling(cy + radius + 1f));
        float rOuter = radius + 0.7f;
        float rOuterSq = rOuter * rOuter;
        for (int y = y0; y <= y1; y++)
        {
            float dy = y + 0.5f - cy;
            float dySq = dy * dy;
            int row = y * RenderWidth;
            for (int x = x0; x <= x1; x++)
            {
                float dx = x + 0.5f - cx;
                float dSq = dx * dx + dySq;
                if (dSq >= rOuterSq) continue;
                float d = MathF.Sqrt(dSq);
                float cov = Math.Clamp(rOuter - d, 0f, 1f);
                BlendPixel((row + x) * 4, r, g, b, alpha * cov);
            }
        }
    }

    void DrawTaperedLine(float x0, float y0, float x1, float y1, float halfW, byte r, byte g, byte b, float maxAlpha)
    {
        float dx = x1 - x0, dy = y1 - y0;
        float lenSq = dx * dx + dy * dy;
        if (lenSq < 1f) return;
        int bx0 = Math.Max(0, (int)Math.Floor(Math.Min(x0, x1) - halfW - 1f));
        int bx1 = Math.Min(RenderWidth - 1, (int)Math.Ceiling(Math.Max(x0, x1) + halfW + 1f));
        int by0 = Math.Max(0, (int)Math.Floor(Math.Min(y0, y1) - halfW - 1f));
        int by1 = Math.Min(RenderHeight - 1, (int)Math.Ceiling(Math.Max(y0, y1) + halfW + 1f));
        float invLenSq = 1f / lenSq;
        for (int y = by0; y <= by1; y++)
        {
            float py = y + 0.5f;
            int row = y * RenderWidth;
            for (int x = bx0; x <= bx1; x++)
            {
                float px = x + 0.5f;
                float t = Math.Clamp(((px - x0) * dx + (py - y0) * dy) * invLenSq, 0f, 1f);
                float projX = x0 + dx * t;
                float projY = y0 + dy * t;
                float dist = MathF.Sqrt((px - projX) * (px - projX) + (py - projY) * (py - projY));
                float hw = halfW * (0.35f + 0.65f * t) + 0.65f;
                if (dist >= hw) continue;
                float cov = Math.Clamp(hw - dist, 0f, 1f);
                BlendPixel((row + x) * 4, r, g, b, maxAlpha * t * cov);
            }
        }
    }

    static float DistToSegmentSq(float px, float py, float ax, float ay, float bx, float by)
    {
        float dx = bx - ax, dy = by - ay;
        float lenSq = dx * dx + dy * dy;
        if (lenSq < 1e-4f) { float ox = px - ax, oy = py - ay; return ox * ox + oy * oy; }
        float t = Math.Clamp(((px - ax) * dx + (py - ay) * dy) * (1f / lenSq), 0f, 1f);
        float rx = px - (ax + dx * t);
        float ry = py - (ay + dy * t);
        return rx * rx + ry * ry;
    }

    void DrawVolcanicRock(
        ReadOnlySpan<float> vx, ReadOnlySpan<float> vy,
        float minX, float maxX, float minY, float maxY,
        float cx, float cy, float r, float alpha, float hot, bool light,
        bool drawCrack, float crackPulse, bool isLarge,
        float c0x, float c0y, float cmx, float cmy, float c1x, float c1y)
    {
        int x0 = Math.Max(0, (int)Math.Floor(minX - 1f));
        int x1 = Math.Min(RenderWidth - 1, (int)Math.Ceiling(maxX + 1f));
        int y0 = Math.Max(0, (int)Math.Floor(minY - 1f));
        int y1 = Math.Min(RenderHeight - 1, (int)Math.Ceiling(maxY + 1f));
        int n = vx.Length;
        float inv2r = 1f / Math.Max(2f, r * 2f);

        // Volcanic rock shading endpoints (sunlit top-left -> dark basalt bottom-right)
        float lr0, lg0, lb0, lr1, lg1, lb1;
        if (light)
        {
            // Fiery copper-amber sunlit edge + charred volcanic basalt on white glass
            lr0 = 194f; lg0 = 72f; lb0 = 22f;
            lr1 = 24f; lg1 = 15f; lb1 = 13f;
        }
        else
        {
            // Sleek warm volcanic bronze-obsidian on dark glass (zero cold grey look)
            lr0 = 122f + hot * 48f; lg0 = 94f + hot * 20f; lb0 = 78f - hot * 18f;
            lr1 = 18f; lg1 = 15f; lb1 = 16f;
        }

        float coreW = isLarge ? 0.95f : 0.70f;
        float glowW = isLarge ? 2.60f : 1.85f;

        for (int y = y0; y <= y1; y++)
        {
            float py = y + 0.5f;
            int row = y * RenderWidth;
            for (int x = x0; x <= x1; x++)
            {
                float px = x + 0.5f;
                // Point-in-convex-ish-polygon + signed edge distance for crisp anti-aliasing
                bool inside = false;
                float minEdgeDistSq = 1e9f;
                for (int i = 0, j = n - 1; i < n; j = i++)
                {
                    float xi = vx[i], yi = vy[i], xj = vx[j], yj = vy[j];
                    if (((yi > py) != (yj > py)) && (px < (xj - xi) * (py - yi) / (yj - yi + 1e-6f) + xi))
                        inside = !inside;
                    float edSq = DistToSegmentSq(px, py, xi, yi, xj, yj);
                    if (edSq < minEdgeDistSq) minEdgeDistSq = edSq;
                }
                if (!inside && minEdgeDistSq >= 0.25f) continue;
                float minEdgeDist = MathF.Sqrt(minEdgeDistSq);
                float cov = inside ? Math.Clamp(0.5f + minEdgeDist, 0f, 1f) : Math.Clamp(0.5f - minEdgeDist, 0f, 1f);
                if (cov <= 0.01f) continue;

                // Directional 3D rock gradient (top-left sunlit -> bottom-right shadowed)
                float gT = Math.Clamp(((px - cx) + (py - cy)) * inv2r + 0.5f, 0f, 1f);
                float cr = lr0 + (lr1 - lr0) * gT;
                float cg = lg0 + (lg1 - lg0) * gT;
                float cb = lb0 + (lb1 - lb0) * gT;

                // Internal volcanic magma fissure + soft inner glow (strictly clipped inside rock!)
                if (drawCrack)
                {
                    float cdSq = Math.Min(
                        DistToSegmentSq(px, py, c0x, c0y, cmx, cmy),
                        DistToSegmentSq(px, py, cmx, cmy, c1x, c1y));
                    if (cdSq < glowW * glowW)
                    {
                        float cd = MathF.Sqrt(cdSq);
                        float gAmt = Math.Clamp(1f - cd / glowW, 0f, 1f) * crackPulse * 0.65f;
                        cr = cr + (234f - cr) * gAmt;
                        cg = cg + (88f - cg) * gAmt;
                        cb = cb + (12f - cb) * gAmt;
                        if (cd < coreW)
                        {
                            float cAmt = Math.Clamp(1f - cd / coreW, 0f, 1f) * crackPulse;
                            float mr = hot > 0.45f ? 254f : 255f;
                            float mg = hot > 0.45f ? 215f : 138f;
                            float mb = hot > 0.45f ? 150f : 38f;
                            cr = cr + (mr - cr) * cAmt;
                            cg = cg + (mg - cg) * cAmt;
                            cb = cb + (mb - cb) * cAmt;
                        }
                    }
                }

                BlendPixel((row + x) * 4, (byte)Math.Clamp(cr, 0f, 255f), (byte)Math.Clamp(cg, 0f, 255f), (byte)Math.Clamp(cb, 0f, 255f), alpha * cov);
            }
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        pixelStream.Dispose();
    }
}
