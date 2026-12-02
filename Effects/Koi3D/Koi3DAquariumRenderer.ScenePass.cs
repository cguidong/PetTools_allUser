#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using Microsoft.UI.Xaml.Media.Imaging;
using OffWorkWidget;

namespace OffWorkWidget.WinUI;

internal sealed unsafe partial class Koi3DAquariumRenderer
{
    void RenderScene(bool light, int tankOpacity)
    {
        bool opaqueTank = tankOpacity >= 100;
        bool classicWater = waterStyle == 1;
        Array.Fill(zBuffer, float.PositiveInfinity);

        Vector3 keyDir = Vector3.Normalize(new Vector3(0.32f, 0.86f, 0.48f));
        Vector3 rimDir = Vector3.Normalize(new Vector3(-0.45f, 0.54f, -0.68f));
        Vector3 fogCol = classicWater
            ? (light ? new Vector3(178f, 198f, 196f) : new Vector3(11f, 28f, 34f))
            : (light ? new Vector3(200f, 224f, 235f) : new Vector3(10f, 32f, 46f));
        float fogDensity = light ? 0.008f : 0.018f;
        const float lightRestRockFogDensity = 0.022f;
        const float lightRestSceneryFogDensity = 0.018f;

        float tankT = Math.Clamp(tankOpacity / 100f, 0f, 1f);
        byte bgAlpha = opaqueTank ? (byte)255 : (byte)Math.Clamp((int)MathF.Round(tankT * tankT * 255f), 0, 255);
        if (bgAlpha == 0)
        {
            // 0% water opacity fast path: skip hidden water wall/floor/god-ray rasterization completely
            Array.Clear(workBuffer, 0, workBuffer.Length);
        }
        else
        {
            byte[] activeBg = classicWater ? (light ? bgLightClassic : bgDarkClassic) : (light ? bgLight : bgDark);
            Buffer.BlockCopy(activeBg, 0, workBuffer, 0, workBuffer.Length);
            DrawGodRays(light);
            DrawTexturedMesh(floorMesh, Matrix4x4.CreateTranslation(0f, FloorY - 0.12f, 0f), substrateTex, texSize, keyDir, rimDir, fogCol, fogDensity, light, cullBack: true, opaque: true, alphaScale: 1f, causticBoost: light ? 0.14f : 0.28f);
            DrawKoiFloorShadow(light);
            // Smoothly premultiply ONLY the water wall/floor opacity from 0..100% so workBuffer stays
            // strictly premultiplied BGRA throughout the entire pipeline (zero post-pass double-premultiply).
            if (!opaqueTank)
            {
                fixed (byte* fbBg = workBuffer)
                {
                    int totalBytes = width * height * 4;
                    int a = bgAlpha;
                    for (int idx = 0; idx < totalBytes; idx += 4)
                    {
                        fbBg[idx + 0] = (byte)((fbBg[idx + 0] * a + 127) / 255);
                        fbBg[idx + 1] = (byte)((fbBg[idx + 1] * a + 127) / 255);
                        fbBg[idx + 2] = (byte)((fbBg[idx + 2] * a + 127) / 255);
                        fbBg[idx + 3] = bgAlpha;
                    }
                }
            }
        }

        for (int i = 0; i < staticMeshes.Count; i++)
        {
            var inst = staticMeshes[i];
            bool behindRestCountdown = light && inst.World.Translation.X < 0f;
            if (inst.Texture != null)
            {
                float rockFogDensity = light ? 0.016f : fogDensity;
                if (behindRestCountdown)
                    rockFogDensity = lightRestRockFogDensity;
                float sceneryXScale = Math.Clamp(EffectiveAspect / (16f / 9f), 0.76f, 1.34f);
                var rockWorld = inst.World;
                rockWorld.M41 *= sceneryXScale;
                DrawTexturedMesh(inst.Mesh, rockWorld, inst.Texture, inst.TexSize, keyDir, rimDir, fogCol, rockFogDensity, light, cullBack: true, opaque: true, alphaScale: 1f, causticBoost: light ? 0.12f : 0.18f, shadeScale: light ? 0.92f : 0.70f);
            }
            else
                DrawSolidMesh(inst.Mesh, inst.World, inst.SolidColor, keyDir, rimDir, fogCol, behindRestCountdown ? lightRestSceneryFogDensity : fogDensity, light, cullBack: true, opaque: true, alpha: 1f);
        }

        for (int i = 0; i < plants.Count; i++)
        {
            var pl = plants[i];
            float plantFogDensity = light && pl.World.Translation.X < 0f ? lightRestSceneryFogDensity : fogDensity;
            float plantXScale = GetSceneryXScale();
            var plantWorld = pl.World;
            plantWorld.M41 *= plantXScale;
            int pv = Math.Clamp(pl.Variant, 0, plantLeafTextures.Length - 1);
            DrawTexturedMesh(pl.Mesh, plantWorld, plantLeafTextures[pv], 128, keyDir, rimDir, fogCol, plantFogDensity, light,
                cullBack: false, opaque: true, alphaScale: 1f, causticBoost: light ? 0.14f : 0.22f, shadeScale: light ? 0.96f : 0.74f);
        }

        for (int i = 0; i < pellets.Count; i++)
        {
            var p = pellets[i];
            if (p.Eaten) continue;
            uint pCol = p.ColorVariant == 0 ? 0xFF9C5E28u : (p.ColorVariant == 1 ? 0xFFB87333u : 0xFF7E481Eu);
            DrawBillboardSphere(p.Pos, p.Radius, pCol, 1.0f, isBubble: false, light);
        }

        int effSmallR = bigKois.Count >= 2 ? 0 : activeSmallFishCount;
        int sCount = Math.Min(effSmallR, smallFish.Count);
        for (int i = 0; i < sCount; i++)
        {
            var f = smallFish[i];
            float yaw = MathF.Atan2(-f.SmoothDir.Z, f.SmoothDir.X);
            float pitch = MathF.Asin(Math.Clamp(f.SmoothDir.Y, -0.52f, 0.52f));
            Matrix4x4 rot = Matrix4x4.CreateRotationZ(pitch) * Matrix4x4.CreateRotationY(yaw);
            Matrix4x4 world = Matrix4x4.CreateScale(f.Scale) * rot * Matrix4x4.CreateTranslation(f.Pos);

            DrawTexturedMesh(miniBodyMesh, world, miniKoiTex[f.Variant], 128, keyDir, rimDir, fogCol, fogDensity, light, cullBack: true, opaque: true, alphaScale: 1f, causticBoost: 0.12f);

            for (int side = -1; side <= 1; side += 2)
            {
                Vector3 miniEye = Vector3.Transform(new Vector3(0.164f, 0.015f, side * 0.043f), world);
                Vector3 miniEyeNorm = SafeNormalize(Vector3.TransformNormal(new Vector3(0.22f, 0.08f, side), world), Vector3.UnitZ);
                DrawKoiEye(miniEye, miniEyeNorm, 0.014f * f.Scale, f.Variant == 1 ? 0xFFF5C96Bu : 0xFFE68A5Cu, light);
            }

            var miniFinTex = koiFinTextures[f.Variant == 1 ? 1 : (f.Variant == 2 ? 2 : 0)];
            Matrix4x4 miniDorsalWorld = Matrix4x4.CreateRotationY(MathF.Sin(f.WagPhase) * 0.16f) * Matrix4x4.CreateTranslation(-0.02f, 0.054f, 0f) * world;
            DrawTexturedMesh(miniDorsalMesh, miniDorsalWorld, miniFinTex, texSize, keyDir, rimDir, fogCol, fogDensity, light, cullBack: false, opaque: false, alphaScale: 0.78f, causticBoost: 0.06f);

            Matrix4x4 tailLocal = Matrix4x4.CreateRotationY(MathF.Sin(f.WagPhase) * 0.46f) * Matrix4x4.CreateTranslation(-0.21f, 0f, 0f);
            DrawTexturedMesh(miniTailMesh, tailLocal * world, miniFinTex, texSize, keyDir, rimDir, fogCol, fogDensity, light, cullBack: false, opaque: false, alphaScale: 0.84f, causticBoost: 0.08f);
        }

        for (int ki = 0; ki < bigKois.Count; ki++)
        {
            if (ki == HungryFishIndex && hungryFishAway) continue;
            var koi = bigKois[ki];
            float kScale = koi.Scale > 0.01f ? koi.Scale : (fishScale > 0.01f ? fishScale : 0.5f);
            DeformBigKoiMeshes(koi.WagPhase, koi.WagAmp, koi.BodyBend, koi.SwimEffort, koi.MouthOpen);

            float breath = koi.State == KoiBehavior.Cruise ? MathF.Sin(simTime * 1.35f + ki * 1.1f) * 0.016f : 0f;
            Matrix4x4 koiRot = Matrix4x4.CreateRotationX(koi.Roll) * Matrix4x4.CreateRotationZ(koi.Pitch) * Matrix4x4.CreateRotationY(koi.Yaw);
            Vector3 bodyScaleVec = koi.Gender == 1
                ? new Vector3(kScale * 0.98f, kScale * 1.04f, kScale * 1.07f)
                : new Vector3(kScale * 1.04f, kScale * 0.97f, kScale * 0.95f);
            Matrix4x4 koiWorld = Matrix4x4.CreateScale(bodyScaleVec) * koiRot * Matrix4x4.CreateTranslation(koi.Pos.X, koi.Pos.Y + breath, koi.Pos.Z);

            int kv = Math.Clamp(koi.Variant, 0, 5);
            float bodyCaustic = kv == 4 ? 0.30f : (kv == 5 ? 0.24f : (kv == 3 ? 0.20f : (kv == 1 ? 0.18f : 0.14f)));
            float goldAura = kv == 4 ? 0.50f : (kv == 5 ? 0.42f : 0f);
            if (kv is 4 or 5)
                DrawRareKoiGlow(new Vector3(koi.Pos.X, koi.Pos.Y + breath, koi.Pos.Z - 0.15f), 0.78f * kScale, light);
            DrawTexturedMesh(koi.BodyMesh, koiWorld, koiBodyTextures[kv], texSize, keyDir, rimDir, fogCol, fogDensity, light, cullBack: true, opaque: true, alphaScale: 1f, causticBoost: bodyCaustic, goldAura: goldAura);

            uint eyeCol = kv switch
            {
                5 => 0xFFF2C94Cu,
                4 => 0xFFFDE047u,
                3 => 0xFF93C5FDu,
                _ => 0xFFDF421Cu
            };
            for (int side = -1; side <= 1; side += 2)
            {
                Vector3 eyeWorld = Vector3.Transform(new Vector3(0.81f, 0.062f, side * 0.208f), koiWorld);
                Vector3 eyeNorm = SafeNormalize(Vector3.TransformNormal(new Vector3(0.22f, 0.08f, side), koiWorld), Vector3.UnitZ);
                DrawKoiEye(eyeWorld, eyeNorm, 0.062f * kScale, eyeCol, light);
            }
            DrawKoiBarbels(koiWorld, kv, kScale, koi.WagPhase, light);

            if (koi.MouthOpen > 0.08f)
            {
                Vector3 jawWorld = Vector3.Transform(new Vector3(1.06f, -0.04f, 0f), koiWorld);
                DrawBillboardSphere(jawWorld, (0.045f + koi.MouthOpen * 0.055f) * kScale, 0xFF3B1214u, 0.92f, isBubble: false, light);
            }

            var vTailTex = koiTailTextures[kv];
            var vFinTex = koiFinTextures[kv];
            float finAlpha = kv == 4 ? 0.80f : (kv == 5 ? 0.90f : 0.86f);
            float finGoldAura = goldAura * 0.65f;
            Matrix4x4 tailWorld = Matrix4x4.CreateTranslation(-koi.BodyLen * 0.47f, 0f, 0f) * koiWorld;
            DrawTexturedMesh(koi.TailMesh, tailWorld, vTailTex, texSize, keyDir, rimDir, fogCol, fogDensity, light, cullBack: false, opaque: false, alphaScale: kv == 4 ? 0.86f : 0.92f, causticBoost: bodyCaustic * 0.5f, goldAura: finGoldAura);

            Matrix4x4 dorsalWorld = Matrix4x4.CreateTranslation(-0.08f, koi.BodyH * 0.41f, 0f) * koiWorld;
            DrawTexturedMesh(koi.DorsalMesh, dorsalWorld, vFinTex, texSize, keyDir, rimDir, fogCol, fogDensity, light, cullBack: false, opaque: false, alphaScale: finAlpha, causticBoost: bodyCaustic * 0.30f, goldAura: finGoldAura);

            float curSpeed = koi.Vel.Length();
            float tuck = Math.Clamp((curSpeed - 1.5f) / 3.6f, 0f, 1f);
            float rowMain = MathF.Sin(koi.WagPhase * 0.52f) * (0.28f * (1f - tuck * 0.55f));
            float rowFeather = MathF.Cos(koi.WagPhase * 0.52f) * (0.15f * (1f - tuck * 0.5f));
            float turnTrim = Math.Clamp(koi.YawRate * 0.12f, -0.22f, 0.22f);

            Matrix4x4 pecLWorld = Matrix4x4.CreateRotationZ(-0.18f + rowFeather * 0.45f) * Matrix4x4.CreateRotationY(0.52f - tuck * 0.34f + rowMain - turnTrim) * Matrix4x4.CreateRotationX(0.74f + rowFeather * 0.55f) * Matrix4x4.CreateTranslation(0.42f, -0.11f, 0.20f) * koiWorld;
            DrawTexturedMesh(koi.PecLMesh, pecLWorld, vFinTex, texSize, keyDir, rimDir, fogCol, fogDensity, light, cullBack: false, opaque: false, alphaScale: finAlpha, causticBoost: bodyCaustic * 0.28f, goldAura: finGoldAura);

            Matrix4x4 pecRWorld = Matrix4x4.CreateRotationZ(-0.18f - rowFeather * 0.45f) * Matrix4x4.CreateRotationY(-0.52f + tuck * 0.34f - rowMain - turnTrim) * Matrix4x4.CreateRotationX(-0.74f - rowFeather * 0.55f) * Matrix4x4.CreateTranslation(0.42f, -0.11f, -0.20f) * koiWorld;
            DrawTexturedMesh(koi.PecRMesh, pecRWorld, vFinTex, texSize, keyDir, rimDir, fogCol, fogDensity, light, cullBack: false, opaque: false, alphaScale: finAlpha, causticBoost: bodyCaustic * 0.28f, goldAura: finGoldAura);

            Matrix4x4 pelLWorld = Matrix4x4.CreateScale(0.48f, 0.44f, 0.48f) * Matrix4x4.CreateRotationZ(-0.34f + rowFeather * 0.30f) * Matrix4x4.CreateRotationY(0.26f - tuck * 0.18f + rowMain * 0.45f) * Matrix4x4.CreateRotationX(0.92f) * Matrix4x4.CreateTranslation(-0.08f, -0.24f, 0.10f) * koiWorld;
            DrawTexturedMesh(koi.PecLMesh, pelLWorld, vFinTex, texSize, keyDir, rimDir, fogCol, fogDensity, light, cullBack: false, opaque: false, alphaScale: finAlpha * 0.78f, causticBoost: bodyCaustic * 0.22f, goldAura: finGoldAura);

            Matrix4x4 pelRWorld = Matrix4x4.CreateScale(0.48f, 0.44f, 0.48f) * Matrix4x4.CreateRotationZ(-0.34f - rowFeather * 0.30f) * Matrix4x4.CreateRotationY(-0.26f + tuck * 0.18f - rowMain * 0.45f) * Matrix4x4.CreateRotationX(-0.92f) * Matrix4x4.CreateTranslation(-0.08f, -0.24f, -0.10f) * koiWorld;
            DrawTexturedMesh(koi.PecRMesh, pelRWorld, vFinTex, texSize, keyDir, rimDir, fogCol, fogDensity, light, cullBack: false, opaque: false, alphaScale: finAlpha * 0.78f, causticBoost: bodyCaustic * 0.22f, goldAura: finGoldAura);
        }

        uint bubCol = light ? 0xFFFFFFFFu : 0xFFEEFCFCu;
        for (int i = 0; i < bubbles.Count; i++)
        {
            var b = bubbles[i];
            float r = b.Radius * (1f + MathF.Min(0.25f, b.Age * 0.06f));
            DrawBillboardSphere(b.Pos, r, bubCol, light ? 0.65f : 0.54f, isBubble: true, light);
        }
        for (int i = 0; i < splashDrops.Count; i++)
        {
            var d = splashDrops[i];
            DrawBillboardSphere(d.Pos, 0.024f, light ? 0xFF607A80u : 0xFFEEFCFCu, 0.72f, isBubble: false, light);
        }
        for (int i = 0; i < stardusts.Count; i++)
        {
            var sd = stardusts[i];
            float fade = Math.Clamp(1f - sd.Age / sd.Life, 0f, 1f);
            float twinkle = sd.TintMode == 1
                ? 0.69f + 0.31f * MathF.Sin(sd.Age * (7f + sd.Phase) + sd.Phase)
                : 0.48f + 0.52f * MathF.Sin(MathF.PI * MathF.Min(1f, sd.Age / (sd.Life * 0.54f)));
            DrawStardustSparkle(sd.Pos, sd.Radius, fade * twinkle, light, sd.TintMode);
        }

        DrawWaterSurfaceAndRipples(light, drawSurfaceShimmer: bgAlpha > 0);
    }

    void DrawGodRays(bool light)
    {
        ReadOnlySpan<float> rayX = stackalloc float[] { 0.28f, 0.52f, 0.76f };
        ReadOnlySpan<float> rayW = stackalloc float[] { 0.14f, 0.17f, 0.13f };
        float baseAlpha = light ? 0.15f : 0.12f;
        double localHour = DateTime.Now.TimeOfDay.TotalHours;
        float eveningWarmth = (float)Math.Clamp(1.0 - Math.Abs(localHour - 18.0) / 1.5, 0.0, 1.0);
        eveningWarmth = eveningWarmth * eveningWarmth * (3f - 2f * eveningWarmth);
        float addB = (light ? 216f : 210f) - (light ? 22f : 12f) * eveningWarmth;
        float addG = (light ? 226f : 242f) + (light ? 12f : 6f) * eveningWarmth;
        float addR = (light ? 222f : 238f) + (light ? 28f : 16f) * eveningWarmth;
        float invH = 1f / height;

        fixed (byte* fb = workBuffer)
        {
            for (int r = 0; r < 3; r++)
            {
                float cx = (rayX[r] + MathF.Sin(simTime * 0.36f + r * 1.9f) * 0.022f) * width;
                float halfW = rayW[r] * width;
                float invHalfW = 1f / halfW;
                float rayAlpha = baseAlpha + MathF.Sin(simTime * 0.72f + r * 1.9f) * 0.03f;

                for (int y = 0; y < height; y++)
                {
                    float fy = y * invH;
                    float vFade = (1f - fy) * (1f - fy * 0.55f) * rayAlpha;
                    float shift = cx + y * 0.19f;
                    int x0 = Math.Max(0, (int)(shift - halfW));
                    int x1 = Math.Min(width - 1, (int)(shift + halfW));
                    byte* row = fb + y * width * 4;
                    for (int x = x0; x <= x1; x++)
                    {
                        float dx = (x - shift) * invHalfW;
                        float hFade = 1f - dx * dx;
                        if (hFade <= 0f) continue;
                        float a = vFade * hFade * hFade;
                        byte* px = row + x * 4;
                        int b = px[0] + (int)(addB * a);
                        int g = px[1] + (int)(addG * a);
                        int rr = px[2] + (int)(addR * a);
                        px[0] = b > 255 ? (byte)255 : (byte)b;
                        px[1] = g > 255 ? (byte)255 : (byte)g;
                        px[2] = rr > 255 ? (byte)255 : (byte)rr;
                    }
                }
            }
        }
    }

    void DrawKoiFloorShadow(bool light)
    {
        for (int ki = 0; ki < bigKois.Count; ki++)
        {
            if (ki == HungryFishIndex && hungryFishAway) continue;
            DrawSingleKoiFloorShadow(bigKois[ki], light);
        }
    }

    void DrawSingleKoiFloorShadow(BigKoiState koi, bool light)
    {
        float kScale = koi.Scale > 0.01f ? koi.Scale : (fishScale > 0.01f ? fishScale : 0.5f);
        Vector3 shadowPos = new(koi.Pos.X - 0.18f, FloorY - 0.05f, koi.Pos.Z - 0.12f);
        if (!ProjectPoint(shadowPos, out float sx, out float sy, out float sz, out float invW)) return;
        float rx = 1.15f * kScale * invW * width * 0.42f;
        float ry = 0.32f * kScale * invW * height * 0.45f;
        int minX = Math.Max(0, (int)(sx - rx));
        int maxX = Math.Min(width - 1, (int)(sx + rx));
        int minY = Math.Max(0, (int)(sy - ry));
        int maxY = Math.Min(height - 1, (int)(sy + ry));
        float invRx = 1f / MathF.Max(1f, rx);
        float invRy = 1f / MathF.Max(1f, ry);
        float heightFactor = Math.Clamp(1f - (koi.Pos.Y - FloorY) / 5.2f, 0.25f, 0.85f);
        float maxDark = (light ? 0.22f : 0.34f) * heightFactor;

        fixed (byte* fb = workBuffer)
        fixed (float* zb = zBuffer)
        {
            for (int y = minY; y <= maxY; y++)
            {
                float dy = (y - sy) * invRy;
                float dy2 = dy * dy;
                int row = y * width;
                for (int x = minX; x <= maxX; x++)
                {
                    float dx = (x - sx) * invRx;
                    float d2 = dx * dx + dy2;
                    if (d2 >= 1f) continue;
                    int pIdx = row + x;
                    if (sz > zb[pIdx] + 0.02f) continue;
                    float k = 1f - (1f - d2) * maxDark;
                    byte* px = fb + pIdx * 4;
                    px[0] = (byte)(px[0] * k);
                    px[1] = (byte)(px[1] * k);
                    px[2] = (byte)(px[2] * k);
                }
            }
        }
    }

    void DrawWaterSurfaceAndRipples(bool light, bool drawSurfaceShimmer)
    {
        if (drawSurfaceShimmer)
        {
            Span<float> shimmerByX = stackalloc float[width];
            for (int x = 0; x < width; x++)
            {
                float shimmer = MathF.Sin(x * 0.07f + simTime * 1.6f) * 0.5f + 0.5f;
                shimmerByX[x] = 0.65f + 0.35f * shimmer;
            }
            int surfH = (int)(height * 0.14f);
            float invSurfH = 1f / Math.Max(1, surfH);
            float addB = light ? 198f : 185f, addG = light ? 212f : 225f, addR = light ? 208f : 220f;
            fixed (byte* fb = workBuffer)
            {
                for (int y = 0; y < surfH; y++)
                {
                    float fy = y * invSurfH;
                    float wave = MathF.Sin(fy * 6f + simTime * 1.8f) * 0.5f + 0.5f;
                    float a = (1f - fy) * (light ? 0.10f : 0.13f) * (0.7f + 0.3f * wave);
                    byte* row = fb + y * width * 4;
                    for (int x = 0; x < width; x++)
                    {
                        byte* px = row + x * 4;
                        int dstA = px[3];
                        if (dstA == 0) continue;
                        float pa = a * shimmerByX[x] * (dstA / 255f);
                        int b = px[0] + (int)(addB * pa);
                        int g = px[1] + (int)(addG * pa);
                        int r = px[2] + (int)(addR * pa);
                        px[0] = b > dstA ? (byte)dstA : (byte)b;
                        px[1] = g > dstA ? (byte)dstA : (byte)g;
                        px[2] = r > dstA ? (byte)dstA : (byte)r;
                    }
                }
            }
        }

        for (int i = 0; i < ripples.Count; i++)
        {
            var rp = ripples[i];
            float p = rp.Age / rp.MaxAge;
            float ease = 1f - MathF.Pow(1f - p, 2.2f);
            float radiusWorld = 0.15f + ease * rp.MaxScale * 0.85f;
            float alpha = MathF.Pow(1f - p, 1.35f) * rp.BaseOpacity;
            if (alpha < 0.02f) continue;

            if (!ProjectPoint(new Vector3(rp.X, WaterY, rp.Z), out float cx, out float cy, out _, out float invW))
                continue;
            float rx = radiusWorld * invW * width * 0.92f;
            float ry = rx * 0.24f;
            if (rx < 2f) continue;

            byte rCol = light ? (byte)76 : (byte)228;
            byte gCol = light ? (byte)112 : (byte)250;
            byte bCol = light ? (byte)118 : (byte)246;
            float bandPx = 1.65f;
            int minX = Math.Max(0, (int)MathF.Floor(cx - rx - bandPx - 1f));
            int maxX = Math.Min(width - 1, (int)MathF.Ceiling(cx + rx + bandPx + 1f));
            int minY = Math.Max(0, (int)MathF.Floor(cy - ry - bandPx - 1f));
            int maxY = Math.Min(height - 1, (int)MathF.Ceiling(cy + ry + bandPx + 1f));
            float invRx = 1f / MathF.Max(1f, rx);
            float invRy = 1f / MathF.Max(1f, ry);
            float ringWidth = bandPx * MathF.Max(invRx, invRy);
            float inner = MathF.Max(0f, 1f - ringWidth);
            float innerSquared = inner * inner, outerSquared = (1f + ringWidth) * (1f + ringWidth);
            fixed (byte* fb = workBuffer)
            {
                for (int py = minY; py <= maxY; py++)
                {
                    float ny = (py - cy) * invRy;
                    float ny2 = ny * ny;
                    byte* row = fb + py * width * 4;
                    for (int px = minX; px <= maxX; px++)
                    {
                        float nx = (px - cx) * invRx;
                        float distanceSquared = nx * nx + ny2;
                        if (distanceSquared >= outerSquared || distanceSquared < innerSquared) continue;
                        float dist = MathF.Abs(MathF.Sqrt(distanceSquared) - 1f);
                        if (dist >= ringWidth) continue;
                        float w = 1f - dist / ringWidth;
                        float a = w * w * alpha * (light ? 0.55f : 0.62f);
                        if (a <= 0.01f) continue;
                        byte* dst = row + px * 4;
                        float inv = 1f - a;
                        dst[0] = (byte)(dst[0] * inv + bCol * a);
                        dst[1] = (byte)(dst[1] * inv + gCol * a);
                        dst[2] = (byte)(dst[2] * inv + rCol * a);
                        int newA = (int)(dst[3] * inv + 255f * a + 0.5f);
                        dst[3] = newA > 255 ? (byte)255 : (byte)newA;
                    }
                }
            }
        }
    }

    void DrawRareKoiGlow(Vector3 worldPos, float worldRadius, bool light)
    {
        if (!ProjectPoint(worldPos, out float sx, out float sy, out float sz, out float invW)) return;
        float rPx = Math.Clamp(worldRadius * invW * width * 0.52f, 10f, 44f);
        int minX = Math.Max(0, (int)MathF.Floor(sx - rPx));
        int maxX = Math.Min(width - 1, (int)MathF.Ceiling(sx + rPx));
        int minY = Math.Max(0, (int)MathF.Floor(sy - rPx * 0.72f));
        int maxY = Math.Min(height - 1, (int)MathF.Ceiling(sy + rPx * 0.72f));
        float invRx = 1f / rPx;
        float invRy = 1f / (rPx * 0.72f);
        float pulse = 0.84f + 0.16f * MathF.Sin(simTime * 2.4f);
        float baseStrength = (light ? 0.22f : 0.28f) * pulse;
        // Warm sunlit gold halo
        float gr = 255f, gg = light ? 204f : 216f, gb = light ? 76f : 92f;
        fixed (byte* fb = workBuffer)
        fixed (float* zb = zBuffer)
        {
            for (int y = minY; y <= maxY; y++)
            {
                float dy = (y - sy) * invRy;
                float dy2 = dy * dy;
                int rowIdx = y * width;
                byte* row = fb + rowIdx * 4;
                for (int x = minX; x <= maxX; x++)
                {
                    if (sz > zb[rowIdx + x] + 0.08f) continue;
                    float dx = (x - sx) * invRx;
                    float d2 = dx * dx + dy2;
                    if (d2 >= 1f) continue;
                    float falloff = 1f - d2;
                    float a = falloff * falloff * baseStrength;
                    if (a <= 0.008f) continue;
                    byte* dst = row + x * 4;
                    float invA = 1f - a;
                    int outA = (int)(dst[3] * invA + 255f * a + 0.5f);
                    if (outA > 255) outA = 255;
                    dst[3] = (byte)outA;
                    if (!light)
                    {
                        dst[0] = (byte)Math.Min(outA, dst[0] + (int)(gb * a));
                        dst[1] = (byte)Math.Min(outA, dst[1] + (int)(gg * a));
                        dst[2] = (byte)Math.Min(outA, dst[2] + (int)(gr * a));
                    }
                    else
                    {
                        dst[0] = (byte)Math.Clamp((int)(dst[0] * invA + gb * a), 0, outA);
                        dst[1] = (byte)Math.Clamp((int)(dst[1] * invA + gg * a), 0, outA);
                        dst[2] = (byte)Math.Clamp((int)(dst[2] * invA + gr * a), 0, outA);
                    }
                }
            }
        }
    }

    void DrawStardustSparkle(Vector3 worldPos, float worldRadius, float alpha, bool light, byte tintMode)
    {
        if (alpha < 0.03f || !ProjectPoint(worldPos, out float sx, out float sy, out float sz, out float invW)) return;
        float rPx = Math.Clamp(worldRadius * invW * width * (light ? 2.15f : 1.95f), 2.6f, 6.2f);
        int minX = Math.Max(0, (int)MathF.Floor(sx - rPx - 1f));
        int maxX = Math.Min(width - 1, (int)MathF.Ceiling(sx + rPx + 1f));
        int minY = Math.Max(0, (int)MathF.Floor(sy - rPx - 1f));
        int maxY = Math.Min(height - 1, (int)MathF.Ceiling(sy + rPx + 1f));

        // Pure luminous starlight: pearlescent white-gold core + delicate golden halo (never dark/muddy).
        float coreR, coreG, coreB, haloR, haloG, haloB;
        if (tintMode == 1)
        {
            // 琉璃金鲤: crisp pearl-white center + airy champagne-gold glint
            coreR = 255f; coreG = 254f; coreB = 246f;
            haloR = 255f; haloG = light ? 222f : 232f; haloB = light ? 132f : 156f;
        }
        else if (tintMode == 2)
        {
            // Silver mist
            coreR = 252f; coreG = 254f; coreB = 255f;
            haloR = 204f; haloG = 222f; haloB = 238f;
        }
        else
        {
            // 墨玉金龙: bright sunlit-white center + warm gilded-gold rays
            coreR = 255f; coreG = 252f; coreB = 236f;
            haloR = 255f; haloG = light ? 208f : 216f; haloB = light ? 96f : 108f;
        }
        float invR = 1f / rPx;

        fixed (byte* fb = workBuffer)
        fixed (float* zb = zBuffer)
        {
            for (int y = minY; y <= maxY; y++)
            {
                float dy = MathF.Abs(y - sy) * invR;
                int rowIdx = y * width;
                byte* row = fb + rowIdx * 4;
                for (int x = minX; x <= maxX; x++)
                {
                    if (sz > zb[rowIdx + x] + 0.004f) continue;
                    float dx = MathF.Abs(x - sx) * invR;
                    float dist2 = dx * dx + dy * dy;
                    if (dist2 > 1.15f) continue;
                    // Delicate 4-point diamond star rays + airy soft halo (no fat opaque dot)
                    float radial = MathF.Max(0f, 1f - dist2 * 0.92f);
                    float halo = radial * radial * radial * 0.42f;
                    float rayH = MathF.Max(0f, 1f - (dx * 0.95f + dy * 4.4f));
                    float rayV = MathF.Max(0f, 1f - (dy * 0.95f + dx * 4.4f));
                    float star = MathF.Min(1f, (rayH + rayV) * 0.92f);
                    float intensity = MathF.Min(1f, halo + star * 0.88f);
                    float a = intensity * alpha * (light ? 0.78f : 0.90f);
                    if (a <= 0.015f) continue;
                    float coreMix = MathF.Min(1f, star * 1.15f);
                    float sr = haloR + (coreR - haloR) * coreMix;
                    float sg = haloG + (coreG - haloG) * coreMix;
                    float sb = haloB + (coreB - haloB) * coreMix;
                    byte* dst = row + x * 4;
                        float inv = 1f - a;
                        int newA = (int)(dst[3] * inv + 255f * a + 0.5f);
                        if (newA > 255) newA = 255;
                        dst[3] = (byte)newA;
                        if (!light)
                        {
                            dst[0] = (byte)Math.Min(newA, dst[0] + (int)(sb * a * 0.88f));
                            dst[1] = (byte)Math.Min(newA, dst[1] + (int)(sg * a * 0.88f));
                            dst[2] = (byte)Math.Min(newA, dst[2] + (int)(sr * a * 0.88f));
                        }
                        else
                        {
                            // Luminous screen-blended starlight on light pond: brightens cleanly without muddy spots
                            dst[0] = (byte)Math.Min(newA, (int)(dst[0] * inv + sb * a + (newA - dst[0]) * star * alpha * 0.35f));
                            dst[1] = (byte)Math.Min(newA, (int)(dst[1] * inv + sg * a + (newA - dst[1]) * star * alpha * 0.35f));
                            dst[2] = (byte)Math.Min(newA, (int)(dst[2] * inv + sr * a + (newA - dst[2]) * star * alpha * 0.35f));
                        }
                }
            }
        }
    }

    void DrawKoiEye(Vector3 worldPos, Vector3 outwardNormal, float worldRadius, uint irisArgb, bool light)
    {
        Vector3 toCam = SafeNormalize(camPos - worldPos, Vector3.UnitZ);
        if (Vector3.Dot(outwardNormal, toCam) < 0.06f) return;
        if (!ProjectPoint(worldPos, out float sx, out float sy, out float sz, out float invW)) return;
        float rPx = MathF.Max(1.6f, worldRadius * invW * width * 0.86f);
        float invR = 1f / rPx;
        int minX = Math.Max(0, (int)MathF.Floor(sx - rPx - 1f));
        int maxX = Math.Min(width - 1, (int)MathF.Ceiling(sx + rPx + 1f));
        int minY = Math.Max(0, (int)MathF.Floor(sy - rPx - 1f));
        int maxY = Math.Min(height - 1, (int)MathF.Ceiling(sy + rPx + 1f));

        float irR = (irisArgb >> 16) & 0xFF;
        float irG = (irisArgb >> 8) & 0xFF;
        float irB = irisArgb & 0xFF;

        fixed (byte* fb = workBuffer)
        fixed (float* zb = zBuffer)
        {
            for (int y = minY; y <= maxY; y++)
            {
                float dy = (y - sy) * invR;
                int rowIdx = y * width;
                byte* row = fb + rowIdx * 4;
                for (int x = minX; x <= maxX; x++)
                {
                    if (sz > zb[rowIdx + x] + 0.0006f) continue;
                    float dx = (x - sx) * invR;
                    float d = MathF.Sqrt(dx * dx + dy * dy);
                    if (d > 1.0f) continue;

                    float aa = Math.Clamp((1.0f - d) * rPx * 1.15f, 0f, 1f);
                    float r, g, b;
                    if (d > 0.84f)
                    {
                        r = 34f; g = 38f; b = 46f;
                    }
                    else if (d > 0.50f)
                    {
                        float shade = Math.Clamp(0.76f - dy * 0.28f - (d - 0.50f) * 0.35f, 0.45f, 1.15f);
                        r = irR * shade; g = irG * shade; b = irB * shade;
                    }
                    else
                    {
                        float pShade = 1f - d * 0.3f;
                        r = 14f * pShade; g = 18f * pShade; b = 24f * pShade;
                    }

                    float gdx = dx + 0.24f, gdy = dy + 0.26f;
                    float glint = MathF.Exp(-(gdx * gdx + gdy * gdy) * 26f);
                    float bdx = dx - 0.26f, bdy = dy - 0.28f;
                    float bounce = MathF.Exp(-(bdx * bdx + bdy * bdy) * 14f) * (light ? 0.34f : 0.24f);
                    float spec = MathF.Min(1f, glint * 0.98f + bounce);
                    r = r * (1f - spec) + 255f * spec;
                    g = g * (1f - spec) + 255f * spec;
                    b = b * (1f - spec) + 255f * spec;

                    byte* dst = row + x * 4;
                    float invA = 1f - aa;
                    dst[0] = (byte)Math.Clamp(dst[0] * invA + b * aa, 0f, 255f);
                    dst[1] = (byte)Math.Clamp(dst[1] * invA + g * aa, 0f, 255f);
                    dst[2] = (byte)Math.Clamp(dst[2] * invA + r * aa, 0f, 255f);
                    if (aa > 0.45f && sz < zb[rowIdx + x]) zb[rowIdx + x] = sz - 0.002f;
                    if (dst[3] < 255)
                    {
                        int na = dst[3] + (int)(aa * 255f);
                        dst[3] = na > 255 ? (byte)255 : (byte)na;
                    }
                }
            }
        }
    }

    void DrawKoiBarbels(Matrix4x4 koiWorld, int kv, float scale, float wagPhase, bool light)
    {
        uint col = kv switch
        {
            5 => 0xFFDCC06Cu,
            4 => 0xFFF5E6B8u,
            3 => 0xFFD2E4F5u,
            2 => 0xFFEAE2D6u,
            _ => 0xFFF2E6DCu
        };
        float sway = MathF.Sin(wagPhase * 0.85f) * 0.022f;
        for (int side = -1; side <= 1; side += 2)
        {
            for (int seg = 0; seg < 6; seg++)
            {
                float f = (seg + 1) / 6f;
                float lx = 0.98f - f * 0.07f - f * f * 0.05f;
                float ly = -0.055f - f * 0.055f - f * f * 0.025f;
                float lz = side * (0.115f + f * 0.095f) + sway * f;
                Vector3 wp = Vector3.Transform(new Vector3(lx, ly, lz), koiWorld);
                float rad = (0.0115f - f * 0.0075f) * scale;
                DrawBillboardSphere(wp, MathF.Max(0.0038f, rad), col, 0.68f - f * 0.36f, isBubble: false, light);
            }
        }
    }

    void DrawBillboardSphere(Vector3 worldPos, float worldRadius, uint argb, float alpha, bool isBubble, bool light)
    {
        if (!ProjectPoint(worldPos, out float sx, out float sy, out float sz, out float invW)) return;
        float rPx = MathF.Max(1.0f, worldRadius * invW * width * 0.86f);
        float invR = 1f / rPx;
        int minX = Math.Max(0, (int)(sx - rPx));
        int maxX = Math.Min(width - 1, (int)(sx + rPx));
        int minY = Math.Max(0, (int)(sy - rPx));
        int maxY = Math.Min(height - 1, (int)(sy + rPx));

        float baseR = (argb >> 16) & 0xFF;
        float baseG = (argb >> 8) & 0xFF;
        float baseB = argb & 0xFF;

        fixed (byte* fb = workBuffer)
        fixed (float* zb = zBuffer)
        {
            for (int y = minY; y <= maxY; y++)
            {
                float dy = (y - sy) * invR;
                float dy2 = dy * dy;
                int row = y * width;
                for (int x = minX; x <= maxX; x++)
                {
                    float dx = (x - sx) * invR;
                    float d2 = dx * dx + dy2;
                    if (d2 > 1f) continue;
                    int pIdx = row + x;
                    if (sz > zb[pIdx]) continue;

                    byte* px = fb + pIdx * 4;
                    if (isBubble)
                    {
                        float rim = d2 * MathF.Sqrt(d2);
                        float spx = dx + 0.35f, spy = dy + 0.35f;
                        float spec = MathF.Max(0f, 1f - (spx * spx + spy * spy) * 4.5f);
                        float pa = MathF.Min(1f, alpha * (0.16f + 0.72f * rim + 0.9f * spec));
                        float inv = 1f - pa;
                        if (light)
                        {
                            float b = Math.Clamp(baseB * (0.72f + 0.28f * spec) - rim * 65f, 0, 255);
                            float g = Math.Clamp(baseG * (0.76f + 0.24f * spec) - rim * 55f, 0, 255);
                            float r = Math.Clamp(baseR * (0.78f + 0.22f * spec) - rim * 50f, 0, 255);
                            px[0] = (byte)(px[0] * inv + b * pa);
                            px[1] = (byte)(px[1] * inv + g * pa);
                            px[2] = (byte)(px[2] * inv + r * pa);
                        }
                        else
                        {
                            px[0] = (byte)(px[0] * inv + baseB * pa);
                            px[1] = (byte)(px[1] * inv + baseG * pa);
                            px[2] = (byte)(px[2] * inv + baseR * pa);
                        }
                        int outA = (int)(px[3] * inv + 255f * pa + 0.5f);
                        px[3] = outA > 255 ? (byte)255 : (byte)outA;
                    }
                    else
                    {
                        float nz = MathF.Sqrt(MathF.Max(0f, 1f - d2));
                        float diff = Math.Clamp(0.45f + 0.55f * (-dx * 0.35f - dy * 0.55f + nz * 0.75f), 0.25f, 1.15f);
                        byte bb = (byte)Math.Clamp(baseB * diff, 0, 255);
                        byte gb = (byte)Math.Clamp(baseG * diff, 0, 255);
                        byte rb = (byte)Math.Clamp(baseR * diff, 0, 255);
                        if (alpha >= 0.99f)
                        {
                            zb[pIdx] = sz;
                            px[0] = bb; px[1] = gb; px[2] = rb; px[3] = 255;
                        }
                        else
                        {
                            float inv = 1f - alpha;
                            px[0] = (byte)(px[0] * inv + bb * alpha);
                            px[1] = (byte)(px[1] * inv + gb * alpha);
                            px[2] = (byte)(px[2] * inv + rb * alpha);
                            int outA = (int)(px[3] * inv + 255f * alpha + 0.5f);
                            px[3] = outA > 255 ? (byte)255 : (byte)outA;
                        }
                    }
                }
            }
        }
    }


}
