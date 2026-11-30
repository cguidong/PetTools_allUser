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
    internal const int StudioThumbW = 288;
    internal const int StudioThumbH = 144;
    static readonly object StudioThumbLock = new();
    static byte[][]? StudioThumbPixels;
    static int StudioThumbPrewarmStarted;

    internal static void PrewarmStudioThumbnailsAsync()
    {
        if (StudioThumbPixels != null) return;
        if (System.Threading.Interlocked.Exchange(ref StudioThumbPrewarmStarted, 1) != 0) return;
        System.Threading.Tasks.Task.Run(() =>
        {
            try { _ = GetStudioThumbnailBytes(0, out _, out _); } catch { }
        });
    }

    private Koi3DAquariumRenderer(int width, int height, bool offscreenStudio)
    {
        _ = offscreenStudio;
        this.width = width;
        this.height = height;
        workBuffer = new byte[width * height * 4];
        readyBuffer = Array.Empty<byte>();
        uiBuffer = Array.Empty<byte>();
        zBuffer = new float[width * height];
        bgLight = Array.Empty<byte>();
        bgDark = Array.Empty<byte>();
        bgLightClassic = Array.Empty<byte>();
        bgDarkClassic = Array.Empty<byte>();
        (koiBodyTextures, koiTailTextures, koiFinTextures) = GetOrBuildSharedKoiTextures(texSize);
        koiFinTex = koiFinTextures[0];
        miniKoiTex = Array.Empty<uint[]>();
        rockeryTex = Array.Empty<uint>();
        substrateTex = Array.Empty<uint>();
        plantLeafTextures = Array.Empty<uint[]>();
        floorMesh = new MeshData();
        bigKoi = BuildBigKoi();
        bigKois.Add(bigKoi);
        miniBodyMesh = new MeshData();
        miniTailMesh = new MeshData();
        miniDorsalMesh = new MeshData();
    }

    internal static Koi3DAquariumRenderer CreateSoloOverlayRenderer(int width, int height)
        => new(width, height, offscreenStudio: true);

    internal byte[] RenderTransparentSoloKoi(int variant, float wagPhase, float wagAmp, float bodyBend, float swimEffort, float yaw, float pitch, float roll, float scale, bool lightTheme, float masterAlpha = 1f)
    {
        int kv = Math.Clamp(variant, 0, 5);
        Array.Clear(workBuffer);
        Array.Fill(zBuffer, float.PositiveInfinity);

        // Slightly elevated 3/4 camera with full veil-tail clearance (visHalfH=1.63, visHalfW=2.10) so nose/tail never clip at any 3D pitch or yaw
        camPos = new Vector3(0f, 1.12f, 6.80f);
        Matrix4x4 view = Matrix4x4.CreateLookAt(camPos, Vector3.Zero, Vector3.UnitY);
        Matrix4x4 proj = Matrix4x4.CreatePerspectiveFieldOfView(0.56f, (float)width / Math.Max(1, height), 0.2f, 20f);
        viewProj = view * proj;
        Matrix4x4.Invert(viewProj, out invViewProj);

        Vector3 keyDir = Vector3.Normalize(new Vector3(0.32f, 0.90f, 0.48f));
        Vector3 rimDir = Vector3.Normalize(new Vector3(-0.42f, 0.55f, -0.62f));
        Vector3 fogCol = lightTheme ? new Vector3(220f, 232f, 236f) : new Vector3(24f, 42f, 52f);
        const float fogDensity = 0.004f;

        DeformBigKoiMeshes(wagPhase, wagAmp, bodyBend, swimEffort);
        Matrix4x4 koiRot = Matrix4x4.CreateRotationX(roll) * Matrix4x4.CreateRotationZ(pitch) * Matrix4x4.CreateRotationY(yaw);
        // Shift +0.42 along local +X so the full nose-to-veil-tail span pivots cleanly around the center of the overlay buffer
        Matrix4x4 koiWorld = Matrix4x4.CreateTranslation(0.42f, 0f, 0f) * Matrix4x4.CreateScale(scale) * koiRot;

        float bodyCaustic = kv == 4 ? 0.30f : (kv == 5 ? 0.24f : (kv == 3 ? 0.20f : (kv == 1 ? 0.18f : 0.14f)));
        float goldAura = kv == 4 ? 0.44f : (kv == 5 ? 0.36f : 0f);
        DrawTexturedMesh(bigKoi.BodyMesh, koiWorld, koiBodyTextures[kv], texSize, keyDir, rimDir, fogCol, fogDensity, light: lightTheme, cullBack: true, opaque: true, alphaScale: 1f, causticBoost: bodyCaustic, goldAura: goldAura);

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
            DrawKoiEye(eyeWorld, eyeNorm, 0.062f * scale, eyeCol, light: lightTheme);
        }
        DrawKoiBarbels(koiWorld, kv, scale, wagPhase, lightTheme);

        var vTailTex = koiTailTextures[kv];
        var vFinTex = koiFinTextures[kv];
        float finAlpha = kv == 4 ? 0.84f : (kv == 5 ? 0.92f : 0.88f);
        float finGoldAura = goldAura * 0.65f;
        Matrix4x4 tailWorld = Matrix4x4.CreateTranslation(-bigKoi.BodyLen * 0.47f, 0f, 0f) * koiWorld;
        DrawTexturedMesh(bigKoi.TailMesh, tailWorld, vTailTex, texSize, keyDir, rimDir, fogCol, fogDensity, light: lightTheme, cullBack: false, opaque: false, alphaScale: kv == 4 ? 0.88f : 0.92f, causticBoost: bodyCaustic * 0.45f, goldAura: finGoldAura);

        Matrix4x4 dorsalWorld = Matrix4x4.CreateTranslation(-0.08f, bigKoi.BodyH * 0.41f, 0f) * koiWorld;
        DrawTexturedMesh(bigKoi.DorsalMesh, dorsalWorld, vFinTex, texSize, keyDir, rimDir, fogCol, fogDensity, light: lightTheme, cullBack: false, opaque: false, alphaScale: finAlpha, causticBoost: bodyCaustic * 0.30f, goldAura: finGoldAura);

        float pecFlutter = MathF.Sin(wagPhase * 0.9f) * 0.14f;
        Matrix4x4 pecLWorld = Matrix4x4.CreateRotationZ(-0.14f + pecFlutter) * Matrix4x4.CreateRotationY(0.54f) * Matrix4x4.CreateRotationX(0.76f) * Matrix4x4.CreateTranslation(0.42f, -0.11f, 0.20f) * koiWorld;
        DrawTexturedMesh(bigKoi.PecLMesh, pecLWorld, vFinTex, texSize, keyDir, rimDir, fogCol, fogDensity, light: lightTheme, cullBack: false, opaque: false, alphaScale: finAlpha, causticBoost: bodyCaustic * 0.28f, goldAura: finGoldAura);

        Matrix4x4 pecRWorld = Matrix4x4.CreateRotationZ(-0.14f - pecFlutter) * Matrix4x4.CreateRotationY(-0.54f) * Matrix4x4.CreateRotationX(-0.76f) * Matrix4x4.CreateTranslation(0.42f, -0.11f, -0.20f) * koiWorld;
        DrawTexturedMesh(bigKoi.PecRMesh, pecRWorld, vFinTex, texSize, keyDir, rimDir, fogCol, fogDensity, light: lightTheme, cullBack: false, opaque: false, alphaScale: finAlpha, causticBoost: bodyCaustic * 0.28f, goldAura: finGoldAura);

        Matrix4x4 pelLWorld = Matrix4x4.CreateScale(0.48f, 0.44f, 0.48f) * Matrix4x4.CreateRotationZ(-0.34f + pecFlutter * 0.5f) * Matrix4x4.CreateRotationY(0.28f) * Matrix4x4.CreateRotationX(0.92f) * Matrix4x4.CreateTranslation(-0.08f, -0.24f, 0.10f) * koiWorld;
        DrawTexturedMesh(bigKoi.PecLMesh, pelLWorld, vFinTex, texSize, keyDir, rimDir, fogCol, fogDensity, light: lightTheme, cullBack: false, opaque: false, alphaScale: finAlpha * 0.78f, causticBoost: bodyCaustic * 0.22f, goldAura: finGoldAura);

        Matrix4x4 pelRWorld = Matrix4x4.CreateScale(0.48f, 0.44f, 0.48f) * Matrix4x4.CreateRotationZ(-0.34f - pecFlutter * 0.5f) * Matrix4x4.CreateRotationY(-0.28f) * Matrix4x4.CreateRotationX(-0.92f) * Matrix4x4.CreateTranslation(-0.08f, -0.24f, -0.10f) * koiWorld;
        DrawTexturedMesh(bigKoi.PecRMesh, pelRWorld, vFinTex, texSize, keyDir, rimDir, fogCol, fogDensity, light: lightTheme, cullBack: false, opaque: false, alphaScale: finAlpha * 0.78f, causticBoost: bodyCaustic * 0.22f, goldAura: finGoldAura);

        if (masterAlpha < 0.995f)
        {
            float ma = Math.Clamp(masterAlpha, 0f, 1f);
            for (int i = 0; i < workBuffer.Length; i += 4)
            {
                if (workBuffer[i + 3] == 0) continue;
                workBuffer[i + 0] = (byte)(workBuffer[i + 0] * ma);
                workBuffer[i + 1] = (byte)(workBuffer[i + 1] * ma);
                workBuffer[i + 2] = (byte)(workBuffer[i + 2] * ma);
                workBuffer[i + 3] = (byte)(workBuffer[i + 3] * ma);
            }
        }
        return workBuffer;
    }

    internal static byte[] GetStudioThumbnailBytes(int variant, out int outWidth, out int outHeight)
    {
        outWidth = StudioThumbW;
        outHeight = StudioThumbH;
        int v = Math.Clamp(variant, 0, 5);
        lock (StudioThumbLock)
        {
            if (StudioThumbPixels == null)
            {
                var renderer = new Koi3DAquariumRenderer(StudioThumbW, StudioThumbH, offscreenStudio: true);
                var cache = new byte[6][];
                for (int i = 0; i < 6; i++)
                    cache[i] = renderer.RenderStudioVariant(i);
                renderer.Dispose();
                StudioThumbPixels = cache;
            }
            return StudioThumbPixels[v];
        }
    }

    byte[] RenderStudioVariant(int kv)
    {
        // Deep studio pond vignette backdrop (BGRA premultiplied opaque)
        for (int y = 0; y < height; y++)
        {
            float ny = (y + 0.5f) / height * 2f - 1f;
            int row = y * width * 4;
            for (int x = 0; x < width; x++)
            {
                float nx = (x + 0.5f) / width * 2f - 1f;
                float dist = MathF.Sqrt(nx * nx * 0.65f + ny * ny);
                float glow = Math.Clamp(1f - dist * 0.72f, 0f, 1f);
                float r = 8f + glow * 20f + (kv == 4 ? glow * 16f : (kv == 5 ? glow * 9f : 0f));
                float g = 24f + glow * 44f + (kv == 4 ? glow * 10f : (kv == 3 ? glow * 10f : 0f));
                float b = 38f + glow * 58f - (kv == 4 ? glow * 4f : 0f);
                int idx = row + x * 4;
                workBuffer[idx + 0] = (byte)Math.Clamp((int)b, 0, 255);
                workBuffer[idx + 1] = (byte)Math.Clamp((int)g, 0, 255);
                workBuffer[idx + 2] = (byte)Math.Clamp((int)r, 0, 255);
                workBuffer[idx + 3] = 255;
            }
        }
        Array.Fill(zBuffer, float.PositiveInfinity);

        // Hero 3/4 top-side angle showing full dorsal markings, veil tail, pectoral fins & gleaming eyes
        camPos = new Vector3(0.06f, 1.55f, 3.15f);
        Vector3 target = new Vector3(0.02f, -0.02f, 0f);
        Matrix4x4 view = Matrix4x4.CreateLookAt(camPos, target, Vector3.UnitY);
        Matrix4x4 proj = Matrix4x4.CreatePerspectiveFieldOfView(0.46f, (float)width / height, 0.2f, 20f);
        viewProj = view * proj;
        Matrix4x4.Invert(viewProj, out invViewProj);

        Vector3 keyDir = Vector3.Normalize(new Vector3(0.35f, 0.88f, 0.45f));
        Vector3 rimDir = Vector3.Normalize(new Vector3(-0.45f, 0.55f, -0.65f));
        Vector3 fogCol = new Vector3(14f, 34f, 42f);
        const float fogDensity = 0.008f;

        DeformBigKoiMeshes(0.88f, 0.14f, 0.16f, 0.75f);
        Matrix4x4 koiRot = Matrix4x4.CreateRotationX(0.18f) * Matrix4x4.CreateRotationZ(0.05f) * Matrix4x4.CreateRotationY(-0.20f);
        Matrix4x4 koiWorld = Matrix4x4.CreateScale(0.92f) * koiRot * Matrix4x4.CreateTranslation(0.08f, -0.02f, 0f);

        float bodyCaustic = kv == 4 ? 0.30f : (kv == 5 ? 0.20f : (kv == 1 ? 0.10f : 0.04f));
        float goldAura = kv == 4 ? 0.50f : (kv == 5 ? 0.42f : 0f);
        if (kv is 4 or 5)
            DrawRareKoiGlow(new Vector3(0.02f, -0.02f, -0.18f), 0.72f, light: false);
        DrawTexturedMesh(bigKoi.BodyMesh, koiWorld, koiBodyTextures[kv], texSize, keyDir, rimDir, fogCol, fogDensity, light: false, cullBack: true, opaque: true, alphaScale: 1f, causticBoost: bodyCaustic, goldAura: goldAura);

        uint eyeCol = kv switch
        {
            5 => 0xFFF2C94Cu,
            4 => 0xFFFDE047u,
            3 => 0xFF93C5FDu,
            _ => 0xFFDF421Cu
        };
        for (int side = -1; side <= 1; side += 2)
        {
            Vector3 eyeWorld = Vector3.Transform(new Vector3(0.80f, 0.055f, side * 0.21f), koiWorld);
            DrawBillboardSphere(eyeWorld, 0.072f * 0.92f, eyeCol, 1.0f, isBubble: false, light: false);
            Vector3 pupilWorld = Vector3.Transform(new Vector3(0.82f, 0.058f, side * 0.245f), koiWorld);
            DrawBillboardSphere(pupilWorld, 0.048f * 0.92f, 0xFF10141Au, 1.0f, isBubble: false, light: false);
        }
        DrawKoiBarbels(koiWorld, kv, 0.92f, 0.88f, light: false);

        var vTailTex = koiTailTextures[kv];
        var vFinTex = koiFinTextures[kv];
        float finAlpha = kv == 4 ? 0.84f : (kv == 5 ? 0.92f : 0.88f);
        float finGoldAura = goldAura * 0.68f;
        Matrix4x4 tailWorld = Matrix4x4.CreateTranslation(-bigKoi.BodyLen * 0.47f, 0f, 0f) * koiWorld;
        DrawTexturedMesh(bigKoi.TailMesh, tailWorld, vTailTex, texSize, keyDir, rimDir, fogCol, fogDensity, light: false, cullBack: false, opaque: false, alphaScale: kv == 4 ? 0.88f : 0.92f, causticBoost: bodyCaustic * 0.5f, goldAura: finGoldAura);

        Matrix4x4 dorsalWorld = Matrix4x4.CreateTranslation(-0.08f, bigKoi.BodyH * 0.41f, 0f) * koiWorld;
        DrawTexturedMesh(bigKoi.DorsalMesh, dorsalWorld, vFinTex, texSize, keyDir, rimDir, fogCol, fogDensity, light: false, cullBack: false, opaque: false, alphaScale: finAlpha, causticBoost: 0f, goldAura: finGoldAura);

        Matrix4x4 pecLWorld = Matrix4x4.CreateRotationZ(-0.14f) * Matrix4x4.CreateRotationY(0.54f) * Matrix4x4.CreateRotationX(0.76f) * Matrix4x4.CreateTranslation(0.42f, -0.11f, 0.20f) * koiWorld;
        DrawTexturedMesh(bigKoi.PecLMesh, pecLWorld, vFinTex, texSize, keyDir, rimDir, fogCol, fogDensity, light: false, cullBack: false, opaque: false, alphaScale: finAlpha, causticBoost: 0f, goldAura: finGoldAura);

        Matrix4x4 pecRWorld = Matrix4x4.CreateRotationZ(-0.14f) * Matrix4x4.CreateRotationY(-0.54f) * Matrix4x4.CreateRotationX(-0.76f) * Matrix4x4.CreateTranslation(0.42f, -0.11f, -0.20f) * koiWorld;
        DrawTexturedMesh(bigKoi.PecRMesh, pecRWorld, vFinTex, texSize, keyDir, rimDir, fogCol, fogDensity, light: false, cullBack: false, opaque: false, alphaScale: finAlpha, causticBoost: 0f, goldAura: finGoldAura);

        if (kv is 4 or 5)
        {
            byte tint = kv == 4 ? (byte)1 : (byte)0;
            ReadOnlySpan<(float x, float y, float z, float r, float a)> stars = stackalloc (float, float, float, float, float)[]
            {
                (-1.12f, 0.24f, 0.25f, 0.020f, 0.92f),
                (-0.92f, -0.20f, 0.30f, 0.017f, 0.80f),
                (-0.68f, 0.34f, 0.15f, 0.016f, 0.78f),
                (-1.26f, -0.02f, 0.20f, 0.014f, 0.68f),
                (-0.35f, 0.38f, 0.28f, 0.015f, 0.72f),
                (0.18f, 0.36f, 0.22f, 0.014f, 0.65f),
                (-0.80f, 0.08f, -0.25f, 0.018f, 0.85f)
            };
            for (int i = 0; i < stars.Length; i++)
                DrawStardustSparkle(new Vector3(stars[i].x, stars[i].y, stars[i].z), stars[i].r, stars[i].a, light: false, tint);
        }

        var output = new byte[workBuffer.Length];
        Buffer.BlockCopy(workBuffer, 0, output, 0, workBuffer.Length);
        return output;
    }


}
