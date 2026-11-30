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
    void DeformBigKoiMeshes(float wagPhase, float wagAmp, float turnBend, float effort, float mouthOpen = 0f)
    {
        float halfL = bigKoi.BodyLen * 0.5f;
        const float waveK = 4.65f;

        var bPos = bigKoi.BodyMesh.Positions;
        var bOrig = bigKoi.BodyOrig;
        for (int i = 0; i < bPos.Length; i++)
        {
            Vector3 o = bOrig[i];
            float u = Math.Clamp((halfL - o.X) / bigKoi.BodyLen, 0f, 1f);
            float headRecoil = -MathF.Sin(wagPhase + 0.35f) * wagAmp * 0.16f * (1f - u) * (1f - u);
            float sWave = MathF.Sin(u * waveK - wagPhase) * wagAmp * MathF.Pow(u, 1.18f);
            float cBend = turnBend * MathF.Pow(u, 1.32f) * 0.42f;
            float jawDx = 0f, jawDy = 0f;
            if (mouthOpen > 0.01f && u < 0.17f)
            {
                float jf = 1f - u / 0.17f;
                float jfSmooth = jf * jf;
                if (o.Y > -0.015f) { jawDx = mouthOpen * jfSmooth * 0.036f; jawDy = mouthOpen * jfSmooth * 0.044f; }
                else { jawDx = -mouthOpen * jfSmooth * 0.022f; jawDy = -mouthOpen * jfSmooth * 0.125f; }
            }
            bPos[i] = new Vector3(o.X + jawDx, o.Y + jawDy, o.Z + headRecoil + sWave + cBend);
        }

        var tPos = bigKoi.TailMesh.Positions;
        var tOrig = bigKoi.TailOrig;
        float tailBaseBend = turnBend * 0.42f;
        for (int i = 0; i < tPos.Length; i++)
        {
            Vector3 o = tOrig[i];
            float uTail = MathF.Max(0f, -o.X / bigKoi.TailLen);
            float phaseLag = waveK + uTail * 3.25f - wagPhase;
            float primarySweep = MathF.Sin(phaseLag) * wagAmp * (1f + uTail * 1.55f);
            float silkFlutter = MathF.Sin(phaseLag * 1.15f - MathF.Abs(o.Y) * 2.4f) * (0.045f + effort * 0.03f) * uTail * uTail;
            float bendFollow = tailBaseBend * (1f + uTail * 1.05f);
            float verticalBillow = MathF.Cos(phaseLag - o.Y * 1.4f) * 0.025f * uTail;
            tPos[i] = new Vector3(o.X, o.Y + verticalBillow, o.Z + primarySweep + silkFlutter + bendFollow);
        }

        var dPos = bigKoi.DorsalMesh.Positions;
        var dOrig = bigKoi.DorsalOrig;
        for (int i = 0; i < dPos.Length; i++)
        {
            Vector3 o = dOrig[i];
            float u = Math.Clamp((halfL - (o.X - 0.08f)) / bigKoi.BodyLen, 0f, 1f);
            float finLag = u * waveK - wagPhase - o.Y * 2.6f;
            float sway = MathF.Sin(finLag) * wagAmp * (0.45f + MathF.Pow(u, 1.15f) * 0.95f);
            float bend = turnBend * MathF.Pow(u, 1.32f) * 0.42f;
            dPos[i] = new Vector3(o.X, o.Y, o.Z + sway + bend);
        }

        DeformPectoral(bigKoi.PecLMesh.Positions, bigKoi.PecOrig, wagPhase, effort, 1f);
        DeformPectoral(bigKoi.PecRMesh.Positions, bigKoi.PecOrig, wagPhase, effort, -1f);
    }

    static void DeformPectoral(Vector3[] pos, Vector3[] orig, float wagPhase, float effort, float sign)
    {
        for (int i = 0; i < pos.Length; i++)
        {
            Vector3 o = orig[i];
            float u = Math.Clamp(-o.X / 0.88f, 0f, 1f);
            float wave = MathF.Sin(u * 4.2f - wagPhase * 0.72f + sign * 0.65f) * (0.085f + effort * 0.035f) * u * u;
            pos[i] = new Vector3(o.X, o.Y + MathF.Cos(u * 3.0f - wagPhase * 0.6f) * 0.024f * u, o.Z + wave);
        }
    }

    static MeshData BuildKoiBodyMesh(float length, float maxH, float maxW, int segU, int segV)
    {
        int vCount = (segU + 1) * (segV + 1);
        var positions = new Vector3[vCount];
        var uvs = new Vector2[vCount];
        int idx = 0;
        for (int i = 0; i <= segU; i++)
        {
            float u = (float)i / segU;
            float x = (0.5f - u) * length;
            float profileH, profileW, centerY;
            if (u < 0.05f)
            {
                float t = u / 0.05f;
                profileH = MathF.Sin(t * MathF.PI * 0.5f) * 0.36f;
                profileW = MathF.Sin(t * MathF.PI * 0.5f) * 0.38f;
                centerY = -0.04f * maxH;
            }
            else
            {
                float t = (u - 0.05f) / 0.95f;
                profileH = MathF.Pow(MathF.Sin(MathF.Pow(t, 0.54f) * MathF.PI), 0.72f) * 0.95f + 0.07f * (1f - t);
                profileW = MathF.Pow(MathF.Sin(MathF.Pow(t, 0.50f) * MathF.PI), 0.76f) * 0.96f + 0.05f * (1f - t);
                centerY = MathF.Sin(MathF.Pow(u, 0.78f) * MathF.PI) * 0.055f * maxH;
            }
            if (i == 0) { profileH = 0.02f; profileW = 0.02f; }
            if (i == segU) { profileH = 0.21f; profileW = 0.098f; }

            float ry = profileH * maxH * 0.5f;
            float rz = profileW * maxW * 0.5f;
            for (int j = 0; j <= segV; j++)
            {
                float v = (float)j / segV;
                float theta = v * MathF.Tau;
                float sinT = MathF.Sin(theta), cosT = MathF.Cos(theta);
                positions[idx] = new Vector3(x, centerY + sinT * ry * (sinT > 0 ? 1.05f : 0.95f), cosT * rz * (sinT > 0 ? 1.03f : 0.94f));
                uvs[idx] = new Vector2(u, v);
                idx++;
            }
        }
        var indices = new List<int>(segU * segV * 6);
        for (int i = 0; i < segU; i++)
        {
            for (int j = 0; j < segV; j++)
            {
                int a = i * (segV + 1) + j, b = (i + 1) * (segV + 1) + j;
                int c = (i + 1) * (segV + 1) + (j + 1), d = i * (segV + 1) + (j + 1);
                indices.Add(a); indices.Add(d); indices.Add(b);
                indices.Add(b); indices.Add(d); indices.Add(c);
            }
        }
        return MeshData.Create(positions, uvs, indices.ToArray());
    }

    static MeshData BuildVeilTailMesh(float length, float spreadH, int segX, int segY)
    {
        var mesh = BuildPlaneMesh(length, spreadH, segX, segY, -length * 0.5f, 0f);
        for (int i = 0; i < mesh.Positions.Length; i++)
        {
            Vector3 p = mesh.Positions[i];
            float frac = Math.Clamp(-p.X / length, 0f, 1f);
            float ny = p.Y / (spreadH * 0.5f);
            float lobeRound = 1f - MathF.Pow(MathF.Abs(ny), 3.2f) * 0.22f * frac;
            float flare = (0.22f + MathF.Sin(frac * MathF.PI * 0.66f) * 0.98f) * lobeRound;
            float notch = MathF.Exp(-ny * ny * 5.2f) * MathF.Pow(frac, 1.25f) * length * 0.36f;
            float tipCurve = MathF.Pow(MathF.Abs(ny), 2.4f) * MathF.Pow(frac, 1.6f) * length * 0.14f;
            mesh.Positions[i] = new Vector3(p.X + notch + tipCurve, p.Y * flare, MathF.Sin(frac * MathF.PI) * ny * ny * 0.095f);
        }
        mesh.RecomputeNormals();
        return mesh;
    }

    static MeshData BuildDorsalMesh(float length, float height)
    {
        var mesh = BuildPlaneMesh(length, height, 8, 3, 0f, height * 0.5f);
        for (int i = 0; i < mesh.Positions.Length; i++)
        {
            Vector3 p = mesh.Positions[i];
            float u = Math.Clamp((length * 0.5f - p.X) / length, 0f, 1f);
            float fy = p.Y / height;
            float arch = MathF.Pow(MathF.Sin(u * MathF.PI), 0.72f) * (1.08f - u * 0.25f);
            mesh.Positions[i] = new Vector3(p.X - fy * length * 0.34f, p.Y * arch, MathF.Sin(u * MathF.PI * 1.5f) * fy * 0.05f);
        }
        mesh.RecomputeNormals();
        return mesh;
    }

    static MeshData BuildPectoralMesh(float length, float width)
    {
        var mesh = BuildPlaneMesh(length, width, 6, 4, -length * 0.5f, 0f);
        for (int i = 0; i < mesh.Positions.Length; i++)
        {
            Vector3 p = mesh.Positions[i];
            float u = Math.Clamp(-p.X / length, 0f, 1f);
            float shape = MathF.Sin(MathF.Pow(u, 0.65f) * MathF.PI * 0.92f + 0.08f) * (0.35f + 0.88f * MathF.Sin(u * MathF.PI * 0.7f));
            mesh.Positions[i] = new Vector3(p.X, p.Y * shape, MathF.Sin(u * MathF.PI) * 0.06f);
        }
        mesh.RecomputeNormals();
        return mesh;
    }

    static MeshData BuildPlaneMesh(float w, float h, int segX, int segY, float offsetX, float offsetY)
    {
        var pos = new Vector3[(segX + 1) * (segY + 1)];
        var uvs = new Vector2[pos.Length];
        int k = 0;
        for (int iy = 0; iy <= segY; iy++)
        {
            float fy = (float)iy / segY;
            for (int ix = 0; ix <= segX; ix++)
            {
                float fx = (float)ix / segX;
                pos[k] = new Vector3((fx - 0.5f) * w + offsetX, (0.5f - fy) * h + offsetY, 0f);
                uvs[k] = new Vector2(fx, fy);
                k++;
            }
        }
        var indices = new List<int>(segX * segY * 6);
        for (int iy = 0; iy < segY; iy++)
        {
            for (int ix = 0; ix < segX; ix++)
            {
                int a = iy * (segX + 1) + ix, b = a + 1, c = a + segX + 1, d = c + 1;
                indices.Add(a); indices.Add(c); indices.Add(b);
                indices.Add(b); indices.Add(c); indices.Add(d);
            }
        }
        return MeshData.Create(pos, uvs, indices.ToArray());
    }

    static MeshData BuildFloorMesh()
    {
        const int sx = 14, sz = 7;
        float fw = TankW + 1.6f, fd = TankD + 1.0f;
        var pos = new Vector3[(sx + 1) * (sz + 1)];
        var uvs = new Vector2[pos.Length];
        int k = 0;
        for (int iz = 0; iz <= sz; iz++)
        {
            float fz = (float)iz / sz;
            float z = (fz - 0.5f) * fd;
            for (int ix = 0; ix <= sx; ix++)
            {
                float fx = (float)ix / sx;
                float x = (fx - 0.5f) * fw;
                float y = MathF.Sin(x * 0.48f) * 0.12f + MathF.Cos(z * 0.72f) * 0.08f + (z < 0f ? -z * 0.08f : 0f);
                pos[k] = new Vector3(x, y, z);
                uvs[k] = new Vector2(fx * 3f, fz * 2f);
                k++;
            }
        }
        var indices = new List<int>(sx * sz * 6);
        for (int iz = 0; iz < sz; iz++)
        {
            for (int ix = 0; ix < sx; ix++)
            {
                int a = iz * (sx + 1) + ix, b = a + 1, c = a + sx + 1, d = c + 1;
                indices.Add(a); indices.Add(c); indices.Add(b);
                indices.Add(b); indices.Add(c); indices.Add(d);
            }
        }
        return MeshData.Create(pos, uvs, indices.ToArray());
    }

    static MeshData BuildCraggyPeakMesh(float radius, float sx, float sy, float sz, float seed)
    {
        // Sculpted layered Qinglong boulder (natural weathered ridge & stepped strata, no sharp paper triangles).
        const int rings = 9, sides = 12;
        var pos = new Vector3[(rings + 1) * (sides + 1)];
        var uvs = new Vector2[pos.Length];
        int k = 0;
        for (int i = 0; i <= rings; i++)
        {
            float h = (float)i / rings; // 0 = broad base, 1 = weathered rounded ridge cap
            // Natural dome-cliff silhouette with gentle rock strata ledges and blunt summit
            float arch = MathF.Sqrt(MathF.Max(0.06f, 1f - MathF.Pow(MathF.Max(0f, h - 0.12f) / 0.94f, 1.85f)));
            float strata = 1f + 0.07f * MathF.Sin(h * 13f + seed);
            float taper = i == rings ? 0.24f : arch * strata;
            float y = (h - 0.42f) * 1.72f * radius * sy;
            float driftX = MathF.Sin(h * 2.1f + seed) * radius * 0.16f;
            for (int j = 0; j <= sides; j++)
            {
                float u = (float)j / sides;
                float theta = u * MathF.Tau + seed * 0.41f;
                // Organic weathered stone silhouette (multi-harmonic relief instead of sharp hex spikes)
                float relief = 0.88f
                    + 0.15f * MathF.Cos(theta * 2f + seed)
                    + 0.09f * MathF.Sin(theta * 3f + h * 3.2f + seed * 1.7f)
                    + 0.05f * MathF.Cos(theta * 5f - h * 2.4f);
                float rx = MathF.Cos(theta) * radius * sx * taper * relief;
                float rz = MathF.Sin(theta) * radius * sz * taper * (0.82f + 0.16f * MathF.Sin(theta * 2f + seed));
                float cragY = (i > 0 && i < rings) ? MathF.Sin(theta * 3f + seed + i * 0.9f) * radius * 0.06f : 0f;
                pos[k] = new Vector3(rx + driftX, y + cragY, rz);
                uvs[k] = new Vector2(u * 1.4f, 1f - h);
                k++;
            }
        }
        var indices = new List<int>(rings * sides * 6);
        for (int i = 0; i < rings; i++)
        {
            for (int j = 0; j < sides; j++)
            {
                int a = i * (sides + 1) + j, b = a + 1, c = a + sides + 1, d = c + 1;
                indices.Add(a); indices.Add(b); indices.Add(c);
                indices.Add(b); indices.Add(d); indices.Add(c);
            }
        }
        return MeshData.Create(pos, uvs, indices.ToArray());
    }

    void AddRockMesh(MeshData mesh, Matrix4x4 world, uint[] texture, int tSize)
    {
        staticMeshes.Add(new StaticMeshInstance(mesh, world, texture, tSize, 0));
        Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        for (int i = 0; i < mesh.Positions.Length; i++)
        {
            Vector3 wp = Vector3.Transform(mesh.Positions[i], world);
            min = Vector3.Min(min, wp);
            max = Vector3.Max(max, wp);
        }
        Vector3 center = (min + max) * 0.5f;
        Vector3 half = (max - min) * 0.5f;
        rockColliders.Add(new RockCollider(
            center.X, center.Y, center.Z,
            MathF.Max(0.16f, half.X * 0.94f),
            MathF.Max(0.14f, half.Y * 0.92f),
            MathF.Max(0.16f, half.Z * 0.92f)));
    }

    void BuildRockeryAndHardware()
    {
        AddRockMesh(BuildCraggyPeakMesh(0.84f, 1.18f, 1.28f, 0.78f, 1.3f), Matrix4x4.CreateRotationZ(-0.14f) * Matrix4x4.CreateRotationY(0.24f) * Matrix4x4.CreateTranslation(-3.75f, FloorY + 0.56f, -1.28f), rockeryTex, texSize);
        AddRockMesh(BuildCraggyPeakMesh(0.66f, 1.12f, 0.92f, 0.72f, 4.1f), Matrix4x4.CreateRotationZ(-0.10f) * Matrix4x4.CreateRotationY(-0.28f) * Matrix4x4.CreateTranslation(-2.98f, FloorY + 0.34f, -1.10f), rockeryTex, texSize);
        AddRockMesh(BuildCraggyPeakMesh(0.50f, 1.32f, 0.54f, 0.68f, 7.6f), Matrix4x4.CreateRotationZ(-0.08f) * Matrix4x4.CreateRotationY(0.52f) * Matrix4x4.CreateTranslation(-2.22f, FloorY + 0.14f, -0.92f), rockeryTex, texSize);
        AddRockMesh(BuildCraggyPeakMesh(0.42f, 1.15f, 0.46f, 0.64f, 10.2f), Matrix4x4.CreateRotationZ(0.06f) * Matrix4x4.CreateRotationY(-0.65f) * Matrix4x4.CreateTranslation(-4.35f, FloorY + 0.12f, -0.86f), rockeryTex, texSize);

        AddRockMesh(BuildCraggyPeakMesh(0.44f, 1.38f, 0.42f, 0.72f, 14.4f), Matrix4x4.CreateRotationZ(0.08f) * Matrix4x4.CreateRotationY(-0.45f) * Matrix4x4.CreateTranslation(3.55f, FloorY + 0.08f, -1.06f), rockeryTex, texSize);
        AddRockMesh(BuildCraggyPeakMesh(0.32f, 1.25f, 0.34f, 0.64f, 17.8f), Matrix4x4.CreateRotationZ(-0.06f) * Matrix4x4.CreateRotationY(0.35f) * Matrix4x4.CreateTranslation(2.96f, FloorY + 0.04f, -0.88f), rockeryTex, texSize);

        var pebbles = new (float X, float Z, float Rx, float Ry, float Rz, float Yaw, uint Col)[]
        {
            (-3.35f, -0.52f, 0.22f, 0.09f, 0.16f, -0.5f, 0xFF7C9AA2u),
            (-1.75f, -0.92f, 0.16f, 0.07f, 0.12f,  0.8f, 0xFF91ACB3u),
            ( 3.22f, -0.56f, 0.20f, 0.08f, 0.15f,  0.4f, 0xFF839FA7u)
        };
        var pebbleMesh = BuildPebbleMesh();
        foreach (var p in pebbles)
        {
            var w = Matrix4x4.CreateScale(p.Rx, p.Ry, p.Rz) * Matrix4x4.CreateRotationY(p.Yaw)
                * Matrix4x4.CreateTranslation(p.X, FloorY + p.Ry * 0.45f, p.Z);
            staticMeshes.Add(new StaticMeshInstance(pebbleMesh, w, null, 0, p.Col));
        }
    }

    static MeshData BuildPebbleMesh()
    {
        const int lat = 4, lon = 6;
        var pos = new Vector3[(lat + 1) * (lon + 1)];
        var uvs = new Vector2[pos.Length];
        int k = 0;
        for (int i = 0; i <= lat; i++)
        {
            float v = (float)i / lat;
            float phi = v * MathF.PI;
            for (int j = 0; j <= lon; j++)
            {
                float u = (float)j / lon;
                float theta = u * MathF.Tau;
                float vx = MathF.Sin(phi) * MathF.Cos(theta);
                float vy = MathF.Cos(phi);
                float vz = MathF.Sin(phi) * MathF.Sin(theta);
                if (vy < 0f) vy *= 0.45f; // flat bottom resting naturally on substrate
                pos[k] = new Vector3(vx, vy, vz);
                uvs[k] = new Vector2(u, v);
                k++;
            }
        }
        var indices = new List<int>(lat * lon * 6);
        for (int i = 0; i < lat; i++)
        {
            for (int j = 0; j < lon; j++)
            {
                int a = i * (lon + 1) + j, b = a + 1, c = a + lon + 1, d = c + 1;
                indices.Add(a); indices.Add(c); indices.Add(b);
                indices.Add(b); indices.Add(c); indices.Add(d);
            }
        }
        return MeshData.Create(pos, uvs, indices.ToArray());
    }

    void BuildWaterPlants()
    {
        AddRibbonPlantCluster(-4.42f, -1.18f, 7, 2.75f, spreadX: 0.42f, spreadZ: 0.34f, sweepDir: -0.75f, archPower: 1.05f);
        AddRibbonPlantCluster(-1.95f, -1.02f, 5, 1.98f, spreadX: 0.38f, spreadZ: 0.30f, sweepDir: 0.85f, archPower: 0.95f);
        AddRibbonPlantCluster(4.12f, -1.12f, 6, 2.10f, spreadX: 0.36f, spreadZ: 0.28f, sweepDir: -0.68f, archPower: 0.98f);

        AddRosetteBroadLeafCluster(-4.18f, -0.78f, 6, 0.88f);
        AddRosetteBroadLeafCluster(-2.42f, -0.76f, 5, 0.78f);
        AddRosetteBroadLeafCluster(3.72f, -0.82f, 5, 0.74f);
    }

    void AddRibbonPlantCluster(float baseX, float baseZ, int count, float maxH, float spreadX, float spreadZ, float sweepDir, float archPower)
    {
        for (int i = 0; i < count; i++)
        {
            float tIndex = count > 1 ? (float)i / (count - 1) : 0.5f;
            float h = maxH * (0.58f + (1f - MathF.Abs(tIndex - 0.45f)) * 0.38f + (RandFloat() - 0.5f) * 0.16f);
            float w = 0.15f + RandFloat() * 0.06f;
            var mesh = BuildPlaneMesh(w, h, 2, 10, 0f, h * 0.5f);

            float fanSign = (tIndex - 0.5f) * 1.45f + sweepDir * 0.72f + (RandFloat() - 0.5f) * 0.28f;
            float bendStrength = (0.42f + RandFloat() * 0.34f) * archPower;
            float sWaveAmp = (0.06f + RandFloat() * 0.07f) * (i % 2 == 0 ? 1f : -1f);
            float sWaveFreq = 3.2f + RandFloat() * 1.4f;
            float twistTotal = (RandFloat() - 0.5f) * 0.85f;
            float zArch = (RandFloat() - 0.5f) * 0.32f;

            for (int v = 0; v < mesh.Positions.Length; v++)
            {
                float u = mesh.Uvs[v].X;
                float frac = Math.Clamp(1f - mesh.Uvs[v].Y, 0f, 1f);
                float localX = (u - 0.5f) * w;
                float widthProfile = MathF.Max(0.06f, MathF.Sin(MathF.Pow(frac, 0.62f) * MathF.PI * 0.90f + 0.10f) * (1f - frac * 0.58f));
                float archX = fanSign * MathF.Pow(frac, 1.72f) * h * 0.34f * bendStrength + MathF.Sin(frac * sWaveFreq) * sWaveAmp * frac;
                float archY = h * (frac - 0.22f * MathF.Pow(frac, 2.55f) * bendStrength * MathF.Min(1.25f, MathF.Abs(fanSign) + 0.35f));
                float archZ = zArch * MathF.Pow(frac, 1.6f) * h * 0.24f;
                float twist = twistTotal * frac;
                float halfW = localX * widthProfile;
                float midribCup = (1f - MathF.Abs(u - 0.5f) * 2f) * 0.022f * widthProfile;
                mesh.Positions[v] = new Vector3(archX + halfW * MathF.Cos(twist), archY, archZ + halfW * MathF.Sin(twist) + midribCup);
            }
            mesh.RecomputeNormals();

            float rootAng = tIndex * MathF.Tau + (RandFloat() - 0.5f) * 0.6f;
            float rootR = (0.10f + RandFloat() * 0.55f);
            Matrix4x4 world = Matrix4x4.CreateRotationY((RandFloat() - 0.5f) * 0.65f)
                * Matrix4x4.CreateTranslation(baseX + MathF.Cos(rootAng) * spreadX * rootR, FloorY - 0.08f, baseZ + MathF.Sin(rootAng) * spreadZ * rootR);

            plants.Add(new PlantBlade
            {
                Mesh = mesh,
                OrigPositions = (Vector3[])mesh.Positions.Clone(),
                World = world,
                Height = h,
                Phase = RandFloat() * MathF.Tau,
                SwayAmp = 0.18f + RandFloat() * 0.14f,
                Color = 0xFF34735Bu,
                Variant = (i % 3 == 1) ? 1 : 0,
                IsBroadLeaf = false
            });
        }
    }

    void AddRosetteBroadLeafCluster(float baseX, float baseZ, int count, float maxH)
    {
        for (int i = 0; i < count; i++)
        {
            float ang = (i / (float)count) * MathF.Tau + (RandFloat() - 0.5f) * 0.45f;
            float h = maxH * (0.62f + RandFloat() * 0.44f);
            float w = 0.26f + RandFloat() * 0.11f;
            var mesh = BuildPlaneMesh(w, h, 2, 7, 0f, h * 0.5f);

            float outward = 0.58f + RandFloat() * 0.40f;
            for (int v = 0; v < mesh.Positions.Length; v++)
            {
                float u = mesh.Uvs[v].X;
                float frac = Math.Clamp(1f - mesh.Uvs[v].Y, 0f, 1f);
                float localX = (u - 0.5f) * w;
                float widthProfile = frac < 0.20f
                    ? 0.16f + (frac / 0.20f) * 0.34f
                    : MathF.Sin(MathF.Pow((frac - 0.15f) / 0.85f, 0.78f) * MathF.PI) * 1.05f;
                widthProfile = MathF.Max(0.05f, widthProfile);
                float reachZ = MathF.Pow(frac, 1.38f) * h * 0.68f * outward;
                float liftY = h * (frac * 0.92f - 0.34f * MathF.Pow(frac, 2.35f) * outward);
                float cup = (1f - MathF.Abs(u - 0.5f) * 2f) * 0.042f * widthProfile;
                float waveEdge = MathF.Sin(frac * 9.0f + i) * 0.012f * MathF.Abs(u - 0.5f) * 2f;
                mesh.Positions[v] = new Vector3(localX * widthProfile, liftY + cup + waveEdge, reachZ);
            }
            mesh.RecomputeNormals();

            Matrix4x4 world = Matrix4x4.CreateRotationY(ang)
                * Matrix4x4.CreateTranslation(baseX + MathF.Cos(ang) * 0.06f, FloorY - 0.05f, baseZ + MathF.Sin(ang) * 0.06f);
            plants.Add(new PlantBlade
            {
                Mesh = mesh,
                OrigPositions = (Vector3[])mesh.Positions.Clone(),
                World = world,
                Height = h,
                Phase = RandFloat() * MathF.Tau,
                SwayAmp = 0.075f + RandFloat() * 0.045f,
                Color = 0xFF2D6A52u,
                Variant = 2,
                IsBroadLeaf = true
            });
        }
    }

    void InitSmallFish()
    {
        for (int i = 0; i < MaxSmallFish; i++)
        {
            float ang = RandFloat() * MathF.Tau;
            Vector3 vel = new Vector3(MathF.Cos(ang), (RandFloat() - 0.5f) * 0.16f, MathF.Sin(ang)) * 1.1f;
            Vector3 dir = SafeNormalize(vel, Vector3.UnitX);
            smallFish.Add(new SmallKoiState
            {
                Pos = PickRandomTankPoint(0.85f, 0.55f, 0.55f),
                Vel = vel,
                Dir = dir,
                SmoothDir = dir,
                WagPhase = RandFloat() * MathF.Tau,
                MaxSpeed = 1.25f + RandFloat() * 0.28f,
                Scale = 0.84f + RandFloat() * 0.30f,
                Variant = i % 3
            });
        }
    }

    void SeedInitialBubbles()
    {
        for (int i = 0; i < 24; i++)
        {
            float ang = RandFloat() * MathF.Tau;
            float rad = MathF.Sqrt(RandFloat()) * 0.20f;
            float r = RandFloat() < 0.65f ? (0.015f + RandFloat() * 0.015f) : (0.028f + RandFloat() * 0.024f);
            float hFrac = RandFloat();
            SpawnBubble(
                oxygenPos.X + MathF.Cos(ang) * rad + (RandFloat() - 0.5f) * hFrac * 0.32f,
                oxygenPos.Y + 0.1f + hFrac * (WaterY - oxygenPos.Y - 0.25f),
                oxygenPos.Z + MathF.Sin(ang) * rad + (RandFloat() - 0.5f) * hFrac * 0.32f,
                r, 0.72f + r * 18f + RandFloat() * 0.3f, 5.5f);
        }
    }

    // ---------------------------------------------------------------------
    // Procedural Texture Generators
    // ---------------------------------------------------------------------

}
