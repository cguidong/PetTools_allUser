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
    bool ProjectPoint(Vector3 worldPos, out float sx, out float sy, out float sz, out float invW)
    {
        Vector4 clip = Vector4.Transform(new Vector4(worldPos, 1f), viewProj);
        if (clip.W <= 0.1f) { sx = sy = sz = invW = 0f; return false; }
        invW = 1f / clip.W;
        sx = (clip.X * invW * 0.5f + 0.5f) * width;
        sy = (0.5f - clip.Y * invW * 0.5f) * height;
        sz = clip.Z * invW;
        return true;
    }

    void EnsureScratch(int count)
    {
        if (scratchPos.Length < count)
        {
            int next = Math.Max(count, scratchPos.Length * 2);
            scratchPos = new Vector3[next];
            scratchNorm = new Vector3[next];
            scratchClip = new Vector4[next];
        }
    }

    void DrawTexturedMesh(MeshData mesh, Matrix4x4 world, uint[] texture, int tSize, Vector3 keyDir, Vector3 rimDir, Vector3 fogCol, float fogDensity, bool light, bool cullBack, bool opaque, float alphaScale, float causticBoost, float goldAura = 0f, float shadeScale = 1f)
    {
        int vCount = mesh.Positions.Length;
        EnsureScratch(vCount);
        Matrix4x4 wvp = world * viewProj;
        for (int i = 0; i < vCount; i++)
        {
            Vector3 p = mesh.Positions[i];
            scratchPos[i] = Vector3.Transform(p, world);
            scratchNorm[i] = SafeNormalize(Vector3.TransformNormal(mesh.Normals[i], world), Vector3.UnitY);
            scratchClip[i] = Vector4.Transform(new Vector4(p, 1f), wvp);
        }

        int[] indices = mesh.Indices;
        Vector2[] uvs = mesh.Uvs;
        int mask = tSize - 1;
        float alphaNorm = alphaScale * (1f / 255f);

        fixed (byte* fb = workBuffer)
        fixed (float* zb = zBuffer)
        fixed (uint* tex = texture)
        {
            for (int t = 0; t < indices.Length; t += 3)
            {
                int i0 = indices[t], i1 = indices[t + 1], i2 = indices[t + 2];
                Vector4 c0 = scratchClip[i0], c1 = scratchClip[i1], c2 = scratchClip[i2];
                if (c0.W <= 0.15f || c1.W <= 0.15f || c2.W <= 0.15f) continue;

                float iw0 = 1f / c0.W, iw1 = 1f / c1.W, iw2 = 1f / c2.W;
                float x0 = (c0.X * iw0 * 0.5f + 0.5f) * width, y0 = (0.5f - c0.Y * iw0 * 0.5f) * height, z0 = c0.Z * iw0;
                float x1 = (c1.X * iw1 * 0.5f + 0.5f) * width, y1 = (0.5f - c1.Y * iw1 * 0.5f) * height, z1 = c1.Z * iw1;
                float x2 = (c2.X * iw2 * 0.5f + 0.5f) * width, y2 = (0.5f - c2.Y * iw2 * 0.5f) * height, z2 = c2.Z * iw2;

                float area = (x1 - x0) * (y2 - y0) - (x2 - x0) * (y1 - y0);
                if (cullBack && area <= 0f) continue;
                if (MathF.Abs(area) < 0.001f) continue;
                float invArea = 1f / area;

                int minX = Math.Max(0, (int)MathF.Floor(MathF.Min(x0, MathF.Min(x1, x2))));
                int maxX = Math.Min(width - 1, (int)MathF.Ceiling(MathF.Max(x0, MathF.Max(x1, x2))));
                int minY = Math.Max(0, (int)MathF.Floor(MathF.Min(y0, MathF.Min(y1, y2))));
                int maxY = Math.Min(height - 1, (int)MathF.Ceiling(MathF.Max(y0, MathF.Max(y1, y2))));
                if (minX > maxX || minY > maxY) continue;

                float l0 = ComputeVertexLight(scratchNorm[i0], keyDir, rimDir, light, !cullBack) * shadeScale;
                float l1 = ComputeVertexLight(scratchNorm[i1], keyDir, rimDir, light, !cullBack) * shadeScale;
                float l2 = ComputeVertexLight(scratchNorm[i2], keyDir, rimDir, light, !cullBack) * shadeScale;

                Vector3 wpCenter = (scratchPos[i0] + scratchPos[i1] + scratchPos[i2]) * (1f / 3f);
                float camDist = Vector3.Distance(camPos, wpCenter);
                float fogFactor = Math.Clamp(1f - MathF.Exp(-fogDensity * fogDensity * camDist * camDist), 0f, 0.72f);
                float invFog = 1f - fogFactor;
                float fogR = fogCol.X * fogFactor, fogG = fogCol.Y * fogFactor, fogB = fogCol.Z * fogFactor;

                Vector3 triNorm = (causticBoost > 0f || !opaque || goldAura > 0f)
                    ? SafeNormalize(scratchNorm[i0] + scratchNorm[i1] + scratchNorm[i2], Vector3.UnitY)
                    : Vector3.UnitY;
                float caustic = 0f;
                if (causticBoost > 0f)
                {
                    float w1 = MathF.Sin(wpCenter.X * 2.4f + simTime * 1.75f + wpCenter.Z * 1.3f) * MathF.Cos(wpCenter.Z * 2.7f - simTime * 1.35f - wpCenter.X * 0.9f);
                    float w2 = MathF.Sin(wpCenter.X * 3.9f - simTime * 1.25f - wpCenter.Z * 2.1f);
                    float upMask = MathF.Max(0.18f, triNorm.Y);
                    caustic = MathF.Max(0f, w1 * 0.72f + w2 * 0.28f) * causticBoost * upMask;
                }
                if (!opaque)
                {
                    // Subtle pearlescent silk Fresnel backlit rim on translucent veil fins
                    Vector3 vDir = SafeNormalize(camPos - wpCenter, Vector3.UnitZ);
                    float fRim = MathF.Pow(1f - Math.Clamp(MathF.Abs(Vector3.Dot(triNorm, vDir)), 0f, 1f), 2.1f);
                    caustic += fRim * (light ? 0.14f : 0.20f);
                }
                if (goldAura > 0f)
                {
                    Vector3 viewDir = SafeNormalize(camPos - wpCenter, Vector3.UnitZ);
                    float ndotv = MathF.Abs(Vector3.Dot(triNorm, viewDir));
                    float rim = MathF.Pow(1f - Math.Clamp(ndotv, 0f, 1f), 1.65f);
                    float pulse = 0.78f + 0.22f * MathF.Sin(simTime * 2.6f + wpCenter.X * 1.9f);
                    float glint = MathF.Max(0f, MathF.Sin(wpCenter.X * 3.4f - simTime * 2.2f) * MathF.Cos(wpCenter.Y * 3.1f + simTime * 1.6f));
                    float gStrength = goldAura * (0.30f + rim * 0.90f + glint * 0.34f) * pulse * invFog;
                    fogR += (light ? 88f : 112f) * gStrength;
                    fogG += (light ? 64f : 86f) * gStrength;
                    fogB += (light ? 14f : 22f) * gStrength;
                }

                Vector2 uv0 = uvs[i0], uv1 = uvs[i1], uv2 = uvs[i2];

                // Incremental edge-function step deltas (avoids per-pixel multiplications)
                float dw0x = (y1 - y2) * invArea, dw0y = (x2 - x1) * invArea;
                float dw1x = (y2 - y0) * invArea, dw1y = (x0 - x2) * invArea;

                float startFx = minX + 0.5f, startFy = minY + 0.5f;
                float rowW0 = ((x1 - startFx) * (y2 - startFy) - (x2 - startFx) * (y1 - startFy)) * invArea;
                float rowW1 = ((x2 - startFx) * (y0 - startFy) - (x0 - startFx) * (y2 - startFy)) * invArea;

                for (int py = minY; py <= maxY; py++)
                {
                    float w0 = rowW0, w1 = rowW1;
                    int row = py * width;
                    for (int px = minX; px <= maxX; px++)
                    {
                        float w2 = 1f - w0 - w1;
                        if (w0 >= 0f && w1 >= 0f && w2 >= 0f)
                        {
                            float z = w0 * z0 + w1 * z1 + w2 * z2;
                            int pIdx = row + px;
                            if (z < zb[pIdx])
                            {
                                int tx = (int)((w0 * uv0.X + w1 * uv1.X + w2 * uv2.X) * tSize) & mask;
                                int ty = (int)((w0 * uv0.Y + w1 * uv1.Y + w2 * uv2.Y) * tSize) & mask;
                                uint texel = tex[ty * tSize + tx];
                                float ta = ((texel >> 24) & 0xFF) * alphaNorm;
                                if (ta >= 0.03f)
                                {
                                    float shade = (w0 * l0 + w1 * l1 + w2 * l2 + caustic) * invFog;
                                    float r = ((texel >> 16) & 0xFF) * shade + fogR;
                                    float g = ((texel >> 8) & 0xFF) * shade + fogG;
                                    float b = (texel & 0xFF) * shade + fogB;

                                    byte rb = r > 255f ? (byte)255 : (r < 0f ? (byte)0 : (byte)r);
                                    byte gb = g > 255f ? (byte)255 : (g < 0f ? (byte)0 : (byte)g);
                                    byte bb = b > 255f ? (byte)255 : (b < 0f ? (byte)0 : (byte)b);
                                    byte* dst = fb + pIdx * 4;

                                    if (opaque && ta >= 0.98f)
                                    {
                                        zb[pIdx] = z;
                                        dst[0] = bb; dst[1] = gb; dst[2] = rb; dst[3] = 255;
                                    }
                                    else
                                    {
                                        float inv = 1f - ta;
                                        dst[0] = (byte)(dst[0] * inv + bb * ta);
                                        dst[1] = (byte)(dst[1] * inv + gb * ta);
                                        dst[2] = (byte)(dst[2] * inv + rb * ta);
                                        int outA = (int)(dst[3] * inv + 255f * ta + 0.5f);
                                        dst[3] = outA > 255 ? (byte)255 : (byte)outA;
                                    }
                                }
                            }
                        }
                        w0 += dw0x;
                        w1 += dw1x;
                    }
                    rowW0 += dw0y;
                    rowW1 += dw1y;
                }
            }
        }
    }

    void DrawSolidMesh(MeshData mesh, Matrix4x4 world, uint color, Vector3 keyDir, Vector3 rimDir, Vector3 fogCol, float fogDensity, bool light, bool cullBack, bool opaque, float alpha)
    {
        int vCount = mesh.Positions.Length;
        EnsureScratch(vCount);
        Matrix4x4 wvp = world * viewProj;
        for (int i = 0; i < vCount; i++)
        {
            Vector3 p = mesh.Positions[i];
            scratchPos[i] = Vector3.Transform(p, world);
            scratchNorm[i] = SafeNormalize(Vector3.TransformNormal(mesh.Normals[i], world), Vector3.UnitY);
            scratchClip[i] = Vector4.Transform(new Vector4(p, 1f), wvp);
        }

        float baseR = (color >> 16) & 0xFF;
        float baseG = (color >> 8) & 0xFF;
        float baseB = color & 0xFF;
        int[] indices = mesh.Indices;

        fixed (byte* fb = workBuffer)
        fixed (float* zb = zBuffer)
        {
            for (int t = 0; t < indices.Length; t += 3)
            {
                int i0 = indices[t], i1 = indices[t + 1], i2 = indices[t + 2];
                Vector4 c0 = scratchClip[i0], c1 = scratchClip[i1], c2 = scratchClip[i2];
                if (c0.W <= 0.15f || c1.W <= 0.15f || c2.W <= 0.15f) continue;

                float iw0 = 1f / c0.W, iw1 = 1f / c1.W, iw2 = 1f / c2.W;
                float x0 = (c0.X * iw0 * 0.5f + 0.5f) * width, y0 = (0.5f - c0.Y * iw0 * 0.5f) * height, z0 = c0.Z * iw0;
                float x1 = (c1.X * iw1 * 0.5f + 0.5f) * width, y1 = (0.5f - c1.Y * iw1 * 0.5f) * height, z1 = c1.Z * iw1;
                float x2 = (c2.X * iw2 * 0.5f + 0.5f) * width, y2 = (0.5f - c2.Y * iw2 * 0.5f) * height, z2 = c2.Z * iw2;

                float area = (x1 - x0) * (y2 - y0) - (x2 - x0) * (y1 - y0);
                if (cullBack && area <= 0f) continue;
                if (MathF.Abs(area) < 0.001f) continue;
                float invArea = 1f / area;

                int minX = Math.Max(0, (int)MathF.Floor(MathF.Min(x0, MathF.Min(x1, x2))));
                int maxX = Math.Min(width - 1, (int)MathF.Ceiling(MathF.Max(x0, MathF.Max(x1, x2))));
                int minY = Math.Max(0, (int)MathF.Floor(MathF.Min(y0, MathF.Min(y1, y2))));
                int maxY = Math.Min(height - 1, (int)MathF.Ceiling(MathF.Max(y0, MathF.Max(y1, y2))));
                if (minX > maxX || minY > maxY) continue;

                float shade = (ComputeVertexLight(scratchNorm[i0], keyDir, rimDir, light, !cullBack)
                             + ComputeVertexLight(scratchNorm[i1], keyDir, rimDir, light, !cullBack)
                             + ComputeVertexLight(scratchNorm[i2], keyDir, rimDir, light, !cullBack)) * (1f / 3f);

                Vector3 wpCenter = (scratchPos[i0] + scratchPos[i1] + scratchPos[i2]) * (1f / 3f);
                float camDist = Vector3.Distance(camPos, wpCenter);
                float fogFactor = Math.Clamp(1f - MathF.Exp(-fogDensity * fogDensity * camDist * camDist), 0f, 0.72f);

                float r = baseR * shade;
                float g = baseG * shade;
                float b = baseB * shade;
                if (fogFactor > 0.005f)
                {
                    r += (fogCol.X - r) * fogFactor;
                    g += (fogCol.Y - g) * fogFactor;
                    b += (fogCol.Z - b) * fogFactor;
                }
                byte rb = (byte)Math.Clamp(r, 0, 255);
                byte gb = (byte)Math.Clamp(g, 0, 255);
                byte bb = (byte)Math.Clamp(b, 0, 255);

                float dw0x = (y1 - y2) * invArea, dw0y = (x2 - x1) * invArea;
                float dw1x = (y2 - y0) * invArea, dw1y = (x0 - x2) * invArea;
                float startFx = minX + 0.5f, startFy = minY + 0.5f;
                float rowW0 = ((x1 - startFx) * (y2 - startFy) - (x2 - startFx) * (y1 - startFy)) * invArea;
                float rowW1 = ((x2 - startFx) * (y0 - startFy) - (x0 - startFx) * (y2 - startFy)) * invArea;

                for (int py = minY; py <= maxY; py++)
                {
                    float w0 = rowW0, w1 = rowW1;
                    int row = py * width;
                    for (int px = minX; px <= maxX; px++)
                    {
                        float w2 = 1f - w0 - w1;
                        if (w0 >= 0f && w1 >= 0f && w2 >= 0f)
                        {
                            float z = w0 * z0 + w1 * z1 + w2 * z2;
                            int pIdx = row + px;
                            if (z < zb[pIdx])
                            {
                                byte* dst = fb + pIdx * 4;
                                if (opaque && alpha >= 0.99f)
                                {
                                    zb[pIdx] = z;
                                    dst[0] = bb; dst[1] = gb; dst[2] = rb; dst[3] = 255;
                                }
                                else
                                {
                                    if (opaque) zb[pIdx] = z;
                                    float inv = 1f - alpha;
                                    dst[0] = (byte)(dst[0] * inv + bb * alpha);
                                    dst[1] = (byte)(dst[1] * inv + gb * alpha);
                                    dst[2] = (byte)(dst[2] * inv + rb * alpha);
                                    dst[3] = 255;
                                }
                            }
                        }
                        w0 += dw0x;
                        w1 += dw1x;
                    }
                    rowW0 += dw0y;
                    rowW1 += dw1y;
                }
            }
        }
    }

    static float ComputeVertexLight(Vector3 n, Vector3 keyDir, Vector3 rimDir, bool lightTheme, bool doubleSided)
    {
        float ndl = Vector3.Dot(n, keyDir);
        if (doubleSided) ndl = MathF.Abs(ndl);
        else ndl = MathF.Max(0f, ndl);
        float hemi = 0.5f + 0.5f * n.Y;
        float rim = MathF.Max(0f, Vector3.Dot(n, rimDir));
        return lightTheme
            ? 0.48f + hemi * 0.24f + ndl * 0.52f + rim * 0.14f
            : 0.34f + hemi * 0.22f + ndl * 0.68f + rim * 0.24f;
    }

    void BlendPixel(int x, int y, byte b, byte g, byte r, float alpha)
    {
        if (x < 0 || x >= width || y < 0 || y >= height) return;
        int idx = (y * width + x) * 4;
        float inv = 1f - alpha;
        workBuffer[idx + 0] = (byte)(workBuffer[idx + 0] * inv + b * alpha);
        workBuffer[idx + 1] = (byte)(workBuffer[idx + 1] * inv + g * alpha);
        workBuffer[idx + 2] = (byte)(workBuffer[idx + 2] * inv + r * alpha);
        int outA = (int)(workBuffer[idx + 3] * inv + 255f * alpha + 0.5f);
        workBuffer[idx + 3] = outA > 255 ? (byte)255 : (byte)outA;
    }

    // ---------------------------------------------------------------------
    // Procedural Geometry Builders
    // ---------------------------------------------------------------------
    BigKoiState BuildBigKoi()
    {
        const float bodyLen = 2.22f, bodyH = 0.68f, bodyW = 0.56f, tailLen = 1.04f;
        var body = BuildKoiBodyMesh(bodyLen, bodyH, bodyW, 24, 16);
        var tail = BuildVeilTailMesh(tailLen, 1.04f, 12, 8);
        var dorsal = BuildDorsalMesh(1.02f, 0.44f);
        var pecL = BuildPectoralMesh(0.88f, 0.54f);
        var pecR = BuildPectoralMesh(0.88f, 0.54f);

        return new BigKoiState
        {
            BodyMesh = body,
            BodyOrig = (Vector3[])body.Positions.Clone(),
            TailMesh = tail,
            TailOrig = (Vector3[])tail.Positions.Clone(),
            DorsalMesh = dorsal,
            DorsalOrig = (Vector3[])dorsal.Positions.Clone(),
            PecLMesh = pecL,
            PecRMesh = pecR,
            PecOrig = (Vector3[])pecL.Positions.Clone(),
            BodyLen = bodyLen,
            BodyH = bodyH,
            TailLen = tailLen,
            Pos = new Vector3(0.4f, 0.05f, 0.1f),
            Vel = new Vector3(-0.95f, 0.04f, 0.12f),
            Dir = new Vector3(-1f, 0f, 0f),
            SmoothDir = new Vector3(-1f, 0f, 0f),
            WanderTarget = new Vector3(-1.4f, 0.15f, 0.1f),
            WanderTimer = 2.4f,
            LastYaw = MathF.PI,
            SwimEffort = 0.75f
        };
    }


}
