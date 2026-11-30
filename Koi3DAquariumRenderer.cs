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

// =========================================================================
// Ultra-Smooth Triple-Buffered Lock-Free Native C# 3D Koi Aquarium Engine
// Runs on a single BelowNormal background thread with unsafe incremental
// rasterization so the WinUI UI thread and glass backdrop never stall.
// =========================================================================
internal sealed unsafe partial class Koi3DAquariumRenderer : IDisposable, IKoi3DInteractionTank
{
    const float TankW = 13.6f, TankH = 5.6f, TankD = 7.4f;
    const float WaterY = 2.15f, FloorY = -2.18f;
    const float SwimHalfW = 8.20f, SwimMinY = -2.75f, SwimMaxY = 2.75f, SwimHalfD = 3.25f;
    const int MaxSmallFish = 12;

    readonly int width, height;
    volatile float renderAspect;
    float EffectiveAspect => renderAspect > 0.1f ? renderAspect : ((float)width / Math.Max(1, height));
    internal void SetDisplayAspect(float aspect) { if (aspect > 0.5f && aspect < 4.0f) renderAspect = aspect; }
    byte[] workBuffer;          // Owned exclusively by worker thread
    readonly object bufferLock = new();
    byte[] readyBuffer;
    bool hasReadyFrame;
    byte[] uiBuffer;            // Owned exclusively by UI thread
    readonly float[] zBuffer;
    readonly WriteableBitmap? bitmap;
    readonly Stream? pixelStream;

    readonly AutoResetEvent frameSignal = new(false);
    readonly Thread? workerThread;
    readonly object inputLock = new();
    volatile bool disposed;
    volatile bool workerFailed;
    internal bool HasFailed => workerFailed;

    // Pending frame request (UI -> Worker)
    float reqDt;
    bool reqPointerInside;
    float reqNdcX, reqNdcY;
    bool reqLightTheme;
    EffectParameters reqParams;
    bool pendingClick;
    float pendingClickNx, pendingClickNy;
    Action? pendingFoodDropped;

    // Cached theme backgrounds (BGRA premultiplied, baked asynchronously on worker thread)
    byte[] bgLight = Array.Empty<byte>();
    byte[] bgDark = Array.Empty<byte>();
    byte[] bgLightClassic = Array.Empty<byte>();
    byte[] bgDarkClassic = Array.Empty<byte>();
    volatile bool texturesReady;
    volatile int waterStyle;
    internal void SetWaterStyle(int style) => waterStyle = style == 1 ? 1 : 0;

    // Procedural textures (ARGB 32-bit packed)
    readonly int texSize = 512;
    uint[][] koiBodyTextures = Array.Empty<uint[]>();
    uint[][] koiTailTextures = Array.Empty<uint[]>();
    uint[][] koiFinTextures = Array.Empty<uint[]>();
    uint[] koiFinTex = Array.Empty<uint>();
    uint[][] miniKoiTex = Array.Empty<uint[]>();
    uint[] rockeryTex = Array.Empty<uint>();
    uint[] substrateTex = Array.Empty<uint>();
    uint[][] plantLeafTextures = Array.Empty<uint[]>();

    // Satiety feedback (prevents robotic infinite pellet inhaling on rapid clicks)
    int bigFeedStreak;
    float bigFeedStreakDecay;
    float bigSatietyTimer;

    // Camera
    readonly Vector3 baseCamPos = new(0f, 1.25f, 10.6f);
    Vector3 camPos = new(0f, 1.25f, 10.6f);
    Matrix4x4 viewProj;
    Matrix4x4 invViewProj;

    // Static & animated 3D meshes
    readonly MeshData floorMesh;
    readonly List<StaticMeshInstance> staticMeshes = new();
    readonly List<RockCollider> rockColliders = new();
    readonly List<PlantBlade> plants = new();

    // Big Hero Koi (1 in single mode, 2..12 in breeding mode)
    readonly BigKoiState bigKoi;
    readonly List<BigKoiState> bigKois = new();
    ((double Scale, int Variant, int Gender)[] Fish, float Familiarity)? reqColony;
    int pendingCelebration;
    int pendingPingFishIndex = -1;
    (PrivacyStore.Koi3DBirthOutcome Outcome, int HighlightVariant, (double Scale, int Variant, int Gender)[] Fish, float Familiarity)? reqBirthCeremony;
    bool birthCeremonyActive;
    bool birthCeremonyRevealed;
    float birthCeremonyAge;
    float birthCeremonyPulseTimer;
    float birthCeremonyVortexTimer;
    PrivacyStore.Koi3DBirthOutcome birthCeremonyOutcome;
    int birthCeremonyHighlightVariant;
    (double Scale, int Variant, int Gender)[]? birthCeremonyNextFish;
    float birthCeremonyNextFam;

    // School of Mini-Koi
    readonly MeshData miniBodyMesh;
    readonly MeshData miniTailMesh;
    readonly MeshData miniDorsalMesh;
    readonly List<SmallKoiState> smallFish = new();
    int activeSmallFishCount = 10;
    BigKoiState? curiousKoi;
    Vector2 hoverAnchor;
    Vector3 curiosityTarget;
    float hoverStillTime, curiosityCooldown;
    float familiarity, curiosityPauseRemaining;
    volatile float hungerAnticipation;
    bool hoverConsumed;
    float imitationCooldown;

    // Dynamic aquarium elements
    readonly Vector3 oxygenPos = new(-3.15f, FloorY + 0.04f, -0.58f);
    readonly List<BubbleState> bubbles = new();
    readonly List<FoodPellet> pellets = new();
    readonly List<SurfaceRipple> ripples = new();
    readonly List<SplashDrop> splashDrops = new();
    readonly List<StardustParticle> stardusts = new();
    readonly List<PendingRipple> pendingRipples = new();

    float simTime;
    float smoothDt = 1f / 60f;
    float oxygenTimer;
    float oxygenRippleTimer;
    long nextAutoFeedAt = Environment.TickCount64 + Random.Shared.Next(180_000, 300_001);
    float fishScale = 0f;
    float windBias = 0f;

    Vector3[] scratchPos = new Vector3[1024];
    Vector3[] scratchNorm = new Vector3[1024];
    Vector4[] scratchClip = new Vector4[1024];

    internal WriteableBitmap Bitmap => bitmap!;
    internal bool IsBirthCeremonyActive => birthCeremonyActive || reqBirthCeremony.HasValue;

    static readonly object SharedTexLock = new();
    static uint[][]? SharedKoiBodyTextures;
    static uint[][]? SharedKoiTailTextures;
    static uint[][]? SharedKoiFinTextures;

    static (uint[][] Body, uint[][] Tail, uint[][] Fin) GetOrBuildSharedKoiTextures(int texSize)
    {
        lock (SharedTexLock)
        {
            if (SharedKoiBodyTextures == null || SharedKoiTailTextures == null || SharedKoiFinTextures == null)
            {
                SharedKoiBodyTextures = new[]
                {
                    BuildChineseKoiTexture(texSize, 0),
                    BuildChineseKoiTexture(texSize, 1),
                    BuildChineseKoiTexture(texSize, 2),
                    BuildChineseKoiTexture(texSize, 3),
                    BuildChineseKoiTexture(texSize, 4),
                    BuildChineseKoiTexture(texSize, 5)
                };
                SharedKoiTailTextures = new[]
                {
                    BuildChineseFinTexture(texSize, isTail: true, variant: 0),
                    BuildChineseFinTexture(texSize, isTail: true, variant: 1),
                    BuildChineseFinTexture(texSize, isTail: true, variant: 2),
                    BuildChineseFinTexture(texSize, isTail: true, variant: 3),
                    BuildChineseFinTexture(texSize, isTail: true, variant: 4),
                    BuildChineseFinTexture(texSize, isTail: true, variant: 5)
                };
                SharedKoiFinTextures = new[]
                {
                    BuildChineseFinTexture(texSize, isTail: false, variant: 0),
                    BuildChineseFinTexture(texSize, isTail: false, variant: 1),
                    BuildChineseFinTexture(texSize, isTail: false, variant: 2),
                    BuildChineseFinTexture(texSize, isTail: false, variant: 3),
                    BuildChineseFinTexture(texSize, isTail: false, variant: 4),
                    BuildChineseFinTexture(texSize, isTail: false, variant: 5)
                };
            }
            return (SharedKoiBodyTextures, SharedKoiTailTextures, SharedKoiFinTextures);
        }
    }

    internal Koi3DAquariumRenderer(int width, int height)
    {
        this.width = width;
        this.height = height;
        renderAspect = (float)width / Math.Max(1, height);
        int bytes = width * height * 4;
        workBuffer = new byte[bytes];
        readyBuffer = new byte[bytes];
        uiBuffer = new byte[bytes];
        zBuffer = new float[width * height];
        bitmap = new WriteableBitmap(width, height);
        pixelStream = bitmap.PixelBuffer.AsStream();

        // Heavy ~25 MiB procedural textures & 4 backdrop buffers are baked on WorkerLoop
        // so switching into 3D Koi never stalls the UI thread.

        floorMesh = BuildFloorMesh();
        BuildRockeryAndHardware();
        BuildWaterPlants();
        bigKoi = BuildBigKoi();
        bigKois.Add(bigKoi);

        miniBodyMesh = BuildKoiBodyMesh(0.44f, 0.135f, 0.112f, 12, 8);
        miniTailMesh = BuildVeilTailMesh(0.26f, 0.23f, 4, 4);
        miniDorsalMesh = BuildDorsalMesh(0.21f, 0.095f);
        InitSmallFish();
        SeedInitialBubbles();
        UpdateCameraMatrix(0f, 0f, false, 0.016f);

        // Single persistent low-priority background thread: zero GC, never preempts UI or DWM.
        workerThread = new Thread(WorkerLoop)
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "Koi3DAquariumWorker"
        };
        workerThread.Start();
        // Settings requests these thumbnails when needed. Do not render all
        // variants while the main aquarium and desktop capture are starting.
    }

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

    void UpdateParameters(EffectParameters parameters)
    {
        activeSmallFishCount = Math.Clamp(parameters.Count - 1, 1, MaxSmallFish);
        float nextScale = (float)Math.Clamp(parameters.Size, 0.5, 1.6);
        fishScale = fishScale <= 0.01f ? nextScale : fishScale + (nextScale - fishScale) * 0.35f;
        if (bigKois.Count == 1)
            bigKois[0].Scale = bigKois[0].Scale <= 0.01f ? nextScale : bigKois[0].Scale + (nextScale - bigKois[0].Scale) * 0.35f;
        windBias = (float)Math.Clamp(parameters.Wind, -1.5, 1.5);
    }

    internal void UpdateColony((double Scale, int Variant, int Gender)[] colony, float familiarity)
    {
        if (colony == null || colony.Length == 0) return;
        var copy = ((double Scale, int Variant, int Gender)[])colony.Clone();
        lock (inputLock) reqColony = (copy, familiarity);
    }

    internal void EnqueueCelebration(bool isBirth)
    {
        lock (inputLock) pendingCelebration = Math.Max(pendingCelebration, isBirth ? 2 : 1);
    }

    void EnsureAquariumTexturesBuilt()
    {
        if (texturesReady || disposed) return;
        bgLight = BuildBackWallBuffer(width, height, light: true, classic: false);
        bgDark = BuildBackWallBuffer(width, height, light: false, classic: false);
        if (disposed) return;
        bgLightClassic = BuildBackWallBuffer(width, height, light: true, classic: true);
        bgDarkClassic = BuildBackWallBuffer(width, height, light: false, classic: true);
        if (disposed) return;
        (koiBodyTextures, koiTailTextures, koiFinTextures) = GetOrBuildSharedKoiTextures(texSize);
        koiFinTex = koiFinTextures[0];
        miniKoiTex = new[]
        {
            BuildMiniKoiTexture(128, 0),
            BuildMiniKoiTexture(128, 1),
            BuildMiniKoiTexture(128, 2)
        };
        if (disposed) return;
        rockeryTex = BuildRockeryTexture(texSize);
        for (int i = 0; i < staticMeshes.Count; i++)
        {
            var sm = staticMeshes[i];
            if (sm.TexSize > 0 && (sm.Texture == null || sm.Texture.Length == 0))
                staticMeshes[i] = new StaticMeshInstance(sm.Mesh, sm.World, rockeryTex, texSize, sm.SolidColor);
        }
        substrateTex = BuildSubstrateTexture(texSize);
        plantLeafTextures = new[]
        {
            BuildPlantLeafTexture(128, 0),
            BuildPlantLeafTexture(128, 1),
            BuildPlantLeafTexture(128, 2)
        };
        texturesReady = true;
    }

    internal void SetHungerAnticipation(float level)
        => hungerAnticipation = Math.Clamp(level, 0f, 1f);

    internal void EnqueuePingFish(int index)
    {
        lock (inputLock) pendingPingFishIndex = index;
    }

    internal void StartBirthCeremony(PrivacyStore.Koi3DBirthOutcome outcome, int highlightVariant, (double Scale, int Variant, int Gender)[] nextFish, float familiarity)
    {
        lock (inputLock)
        {
            reqBirthCeremony = (outcome, highlightVariant, nextFish, familiarity);
            // Clear regular pendingColony so the new fish emerge dramatically at the 1.45s reveal moment.
            reqColony = null;
        }
    }

    void ApplyColony((double Scale, int Variant, int Gender)[] colony, bool dramaticNewborn = false)
    {
        int prevCount = bigKois.Count;
        int targetCount = Math.Clamp(colony.Length, 1, 6);
        while (bigKois.Count < targetCount)
        {
            int idx = bigKois.Count;
            float targetS = (float)Math.Clamp(colony[idx].Scale, 0.40, 1.6);
            var newborn = SpawnSiblingKoi(bigKoi, dramaticNewborn ? 0.16f : targetS, idx);
            newborn.Variant = Math.Clamp(colony[idx].Variant, 0, 5);
            newborn.Gender = colony[idx].Gender == 1 ? 1 : 0;
            newborn.TargetScale = targetS;
            if (dramaticNewborn)
            {
                float ang = idx * 2.4f + RandFloat() * 0.8f;
                newborn.Pos = new Vector3(MathF.Cos(ang) * 0.32f, (RandFloat() - 0.5f) * 0.22f, MathF.Sin(ang) * 0.24f);
                newborn.Vel = new Vector3(MathF.Cos(ang) * 1.45f, 0.08f, MathF.Sin(ang) * 0.85f);
                newborn.SwimEffort = 1.85f;
            }
            bigKois.Add(newborn);
        }
        if (bigKois.Count > targetCount)
            bigKois.RemoveRange(targetCount, bigKois.Count - targetCount);
        for (int i = 0; i < targetCount; i++)
        {
            float targetScale = (float)Math.Clamp(colony[i].Scale, 0.40, 1.6);
            var k = bigKois[i];
            k.TargetScale = targetScale;
            if (!(dramaticNewborn && i >= prevCount))
                k.Scale = k.Scale <= 0.01f ? targetScale : k.Scale + (targetScale - k.Scale) * 0.35f;
            k.Variant = Math.Clamp(colony[i].Variant, 0, 5);
            k.Gender = colony[i].Gender == 1 ? 1 : 0;
        }
    }

    void TriggerPingFish(int index)
    {
        if (index < 0 || index >= bigKois.Count) return;
        var k = bigKois[index];
        k.SwimEffort = 1.75f;
        k.WagAmp = MathF.Max(k.WagAmp, 0.24f);
        SpawnRipple(k.Pos.X, k.Pos.Z, 1.65f, 0.85f);
        pendingRipples.Add(new PendingRipple { X = k.Pos.X, Z = k.Pos.Z, Delay = 0.18f, MaxScale = 2.15f, Opacity = 0.72f });
        byte tint = k.Variant == 4 ? (byte)1 : (byte)0;
        for (int s = 0; s < 10; s++)
        {
            float ang = s * (MathF.Tau / 10f);
            Vector3 offset = new(MathF.Cos(ang) * 0.35f, MathF.Sin(ang * 2f) * 0.16f, MathF.Sin(ang) * 0.28f);
            SpawnStardustWithVel(k.Pos + offset, offset * 1.6f + new Vector3(0f, 0.25f, 0f), 0.018f + RandFloat() * 0.009f, 0.85f, tint);
        }
        for (int b = 0; b < 8; b++)
        {
            SpawnBubble(
                k.Pos.X + (RandFloat() - 0.5f) * 0.55f,
                k.Pos.Y + (RandFloat() - 0.5f) * 0.25f,
                k.Pos.Z + (RandFloat() - 0.5f) * 0.45f,
                0.022f + RandFloat() * 0.020f, 0.90f + RandFloat() * 0.45f, 2.0f);
        }
    }

    void TriggerCelebration(int level)
    {
        // level 1: valid daily feed shimmer; level 2: newborn baby koi golden ripple + bubble burst
        int ripCount = level >= 2 ? 3 : 1;
        int bubCount = level >= 2 ? 14 : 6;
        for (int r = 0; r < ripCount; r++)
            SpawnRipple((RandFloat() - 0.5f) * 2.2f, (RandFloat() - 0.5f) * 1.1f, level >= 2 ? 2.4f + r * 0.5f : 1.75f, level >= 2 ? 0.78f : 0.55f);
        Vector3 anchor = bigKois.Count > 0 ? bigKois[bigKois.Count - 1].Pos : Vector3.Zero;
        for (int b = 0; b < bubCount; b++)
        {
            SpawnBubble(
                anchor.X + (RandFloat() - 0.5f) * 1.3f,
                anchor.Y + (RandFloat() - 0.5f) * 0.5f,
                anchor.Z + (RandFloat() - 0.5f) * 0.9f,
                0.024f + RandFloat() * 0.030f, 0.85f + RandFloat() * 0.55f, 2.4f);
        }
        // 今日首喂/满池献瑞：让鱼群做一段欢快摆尾
        float boost = level >= 2 ? 1.55f : 1.28f;
        for (int i = 0; i < bigKois.Count; i++)
            bigKois[i].SwimEffort = MathF.Max(bigKois[i].SwimEffort, boost);
    }

    BigKoiState SpawnSiblingKoi(BigKoiState template, float scale, int index)
    {
        float angle = index * 2.15f;
        float px = Math.Clamp(MathF.Cos(angle) * 1.9f, -SwimHalfW + 1.3f, SwimHalfW - 1.3f);
        float py = Math.Clamp(MathF.Sin(angle * 1.3f) * 0.55f, SwimMinY + 0.5f, SwimMaxY - 0.5f);
        float pz = Math.Clamp(MathF.Sin(angle) * 0.65f, -SwimHalfD + 0.7f, SwimHalfD - 0.7f);
        float vx = (index % 2 == 0 ? -0.85f : 0.85f);
        return new BigKoiState
        {
            BodyMesh = template.BodyMesh,
            BodyOrig = template.BodyOrig,
            TailMesh = template.TailMesh,
            TailOrig = template.TailOrig,
            DorsalMesh = template.DorsalMesh,
            DorsalOrig = template.DorsalOrig,
            PecLMesh = template.PecLMesh,
            PecRMesh = template.PecRMesh,
            PecOrig = template.PecOrig,
            BodyLen = template.BodyLen,
            BodyH = template.BodyH,
            TailLen = template.TailLen,
            Pos = new Vector3(px, py, pz),
            Vel = new Vector3(vx, 0.03f, (index % 3 - 1) * 0.14f),
            Dir = new Vector3(MathF.Sign(vx), 0f, 0f),
            SmoothDir = new Vector3(MathF.Sign(vx), 0f, 0f),
            WanderTarget = PickRandomTankPoint(0.65f, 0.35f, 0.55f),
            WanderTimer = 1.6f + (index % 4) * 0.7f,
            Yaw = vx < 0 ? MathF.PI : 0f,
            LastYaw = vx < 0 ? MathF.PI : 0f,
            WagPhase = index * 1.37f,
            SwimEffort = 0.72f,
            Scale = scale
        };
    }

    internal void EnqueueClick(float nx, float ny, Action? onFoodDropped = null)
    {
        lock (inputLock)
        {
            pendingClick = true;
            pendingClickNx = nx;
            pendingClickNy = ny;
            pendingFoodDropped = onFoodDropped;
        }
    }

    internal void RequestFrame(float dt, bool pointerInside, float ndcX, float ndcY, bool lightTheme, EffectParameters parameters)
    {
        lock (inputLock)
        {
            if (disposed || workerFailed) return;
            reqDt = MathF.Min(reqDt + dt, 0.08f);
            reqPointerInside = pointerInside;
            reqNdcX = ndcX;
            reqNdcY = ndcY;
            reqLightTheme = lightTheme;
            reqParams = parameters;
            frameSignal.Set();
        }
    }

    internal void TryPresentOnUiThread()
    {
        if (disposed || pixelStream == null || bitmap == null || !Volatile.Read(ref hasReadyFrame)) return;
        lock (bufferLock)
        {
            if (!hasReadyFrame) return;
            (uiBuffer, readyBuffer) = (readyBuffer, uiBuffer);
            hasReadyFrame = false;
        }
        pixelStream.Position = 0;
        pixelStream.Write(uiBuffer, 0, uiBuffer.Length);
        bitmap.Invalidate();
    }

    void WorkerLoop()
    {
        try
        {
            EnsureAquariumTexturesBuilt();
            while (!disposed)
            {
                frameSignal.WaitOne();
            if (disposed) break;

            float dt, ndcX, ndcY;
            bool pointerInside, lightTheme;
            EffectParameters parameters;
            bool doClick = false;
            float clickNx = 0f, clickNy = 0f;
            Action? onFoodDropped = null;
            ((double Scale, int Variant, int Gender)[] Fish, float Familiarity)? pendingColony = null;
            int celebrationLevel = 0;
            int pingFishIndex = -1;
            (float NormX, float DirX, Vector2? CursorTarget)? landReq = null;

            lock (inputLock)
            {
                dt = reqDt;
                reqDt = 0f;
                pointerInside = reqPointerInside;
                ndcX = reqNdcX;
                ndcY = reqNdcY;
                lightTheme = reqLightTheme;
                parameters = reqParams;
                if (pendingClick)
                {
                    doClick = true;
                    clickNx = pendingClickNx;
                    clickNy = pendingClickNy;
                    onFoodDropped = pendingFoodDropped;
                    pendingFoodDropped = null;
                    pendingClick = false;
                }
                if (reqColony != null)
                {
                    pendingColony = reqColony;
                    reqColony = null;
                }
                if (pendingCelebration > 0)
                {
                    celebrationLevel = pendingCelebration;
                    pendingCelebration = 0;
                }
                if (pendingPingFishIndex >= 0)
                {
                    pingFishIndex = pendingPingFishIndex;
                    pendingPingFishIndex = -1;
                }
                landReq = pendingBreachLand;
                pendingBreachLand = null;
                if (reqBirthCeremony is { } bc)
                {
                    birthCeremonyActive = true;
                    birthCeremonyRevealed = false;
                    birthCeremonyAge = 0f;
                    birthCeremonyPulseTimer = 0f;
                    birthCeremonyVortexTimer = 0f;
                    birthCeremonyOutcome = bc.Outcome;
                    birthCeremonyHighlightVariant = bc.HighlightVariant;
                    birthCeremonyNextFish = bc.Fish;
                    birthCeremonyNextFam = bc.Familiarity;
                    reqBirthCeremony = null;
                }
            }
            if (dt <= 0f) continue;
            float clampedDt = Math.Clamp(dt, 0.004f, 0.05f);
            smoothDt += (clampedDt - smoothDt) * 0.30f;
            dt = smoothDt;

            UpdateParameters(parameters);
            if (pendingColony is { } colony && !birthCeremonyActive)
            {
                ApplyColony(colony.Fish);
                if (familiarity != colony.Familiarity) curiousKoi = null;
                familiarity = colony.Familiarity;
            }
            if (celebrationLevel > 0) TriggerCelebration(celebrationLevel);
            if (pingFishIndex >= 0) TriggerPingFish(pingFishIndex);
            if (landReq.HasValue) ApplyBreachLanding(landReq.Value.NormX, landReq.Value.DirX, landReq.Value.CursorTarget);
            if (doClick && ProcessClick(clickNx, clickNy)) onFoodDropped?.Invoke();

            float speedMul = (float)Math.Clamp(parameters.Speed, 0.3, 2.2);
            float sdt = dt * speedMul;
            simTime += sdt;
            if (bigFeedStreakDecay > 0f)
            {
                bigFeedStreakDecay -= dt;
                if (bigFeedStreakDecay <= 0f) bigFeedStreak = 0;
            }
            if (bigSatietyTimer > 0f) bigSatietyTimer = MathF.Max(0f, bigSatietyTimer - dt);

            UpdateCameraMatrix(ndcX, ndcY, pointerInside, dt);
            UpdateBreachSurfaceProjection();
            UpdateFoodPellets(sdt, simTime);
            UpdateKoiCuriosity(dt, pointerInside, new Vector2(ndcX, ndcY));
            UpdateBigKoi(sdt, simTime, pointerInside, ndcX, ndcY);
            UpdateSmallFish(sdt, simTime);
            UpdateEnvironment(sdt, simTime);

            RenderScene(lightTheme, parameters.Opacity);

            // Exchange only references under the lock. Rendering and uploading use independent buffers.
            lock (bufferLock)
            {
                (workBuffer, readyBuffer) = (readyBuffer, workBuffer);
                hasReadyFrame = true;
            }
            }
        }
        catch (ObjectDisposedException) when (disposed) { }
        catch (Exception error)
        {
            // A managed renderer failure must stop this effect, not escape
            // the dedicated Thread entry point and terminate the process.
            workerFailed = true;
            App.RecordFailure(error);
        }
        finally
        {
            lock (inputLock) frameSignal.Dispose();
        }
    }

    bool ProcessClick(float nx, float ny)
    {
        float ndcX = nx * 2f - 1f;
        float ndcY = -(ny * 2f - 1f);
        GetCameraRay(ndcX, ndcY, out Vector3 rayOrigin, out Vector3 rayDir);

        for (int i = 0; i < bigKois.Count; i++)
        {
            if (i == HungryFishIndex && hungryFishAway) continue;
            var k = bigKois[i];
            float ksScale = k.Scale > 0.01f ? k.Scale : fishScale;
            if (RaySphereIntersect(rayOrigin, rayDir, k.Pos, 1.25f * ksScale))
            {
                StartleBigKoi(k, rayOrigin + rayDir * 8f);
                return false;
            }
        }

        float hitX = 0f;
        if (MathF.Abs(rayDir.Z) > 0.001f)
        {
            float tHit = -rayOrigin.Z / rayDir.Z;
            if (tHit > 0.5f && tHit < 30f)
                hitX = rayOrigin.X + rayDir.X * tHit;
        }
        return DropFood(hitX, (RandFloat() - 0.5f) * 1.1f, 8);
    }

    bool DropFood(float? centerX, float? centerZ, int count, bool automatic = false)
    {
        if (pellets.Count >= 26 || count <= 0) return false;
        float dropX = centerX.HasValue ? Math.Clamp(centerX.Value, -3.0f, 3.0f) : (RandFloat() - 0.5f) * 4.2f;
        float dropZ = centerZ.HasValue ? Math.Clamp(centerZ.Value, -1.1f, 1.1f) : (RandFloat() - 0.5f) * 1.6f;
        var feedingBatch = new Koi3DFeedingBatch(automatic);

        for (int i = 0; i < count && pellets.Count < 26; i++)
        {
            float px = Math.Clamp(dropX + (RandFloat() - 0.5f) * 1.9f, -SwimHalfW + 1.05f, SwimHalfW - 1.05f);
            float pz = Math.Clamp(dropZ + (RandFloat() - 0.5f) * 1.2f, -SwimHalfD + 0.72f, SwimHalfD - 0.72f);
            float py = WaterY + 0.45f + RandFloat() * 0.75f;
            pellets.Add(new FoodPellet
            {
                Pos = new Vector3(px, py, pz),
                Vel = new Vector3((RandFloat() - 0.5f) * 0.42f, -2.4f - RandFloat() * 0.6f, (RandFloat() - 0.5f) * 0.42f),
                SinkSpeed = 0.58f + RandFloat() * 0.34f,
                Floating = true,
                Batch = feedingBatch,
                WobblePhase = RandFloat() * MathF.Tau,
                Radius = 0.052f + RandFloat() * 0.02f,
                ColorVariant = i % 3
            });
        }
        return true;
    }

    // ---------------------------------------------------------------------
    // Camera & Raycasting
    // ---------------------------------------------------------------------
    void UpdateCameraMatrix(float ndcX, float ndcY, bool pointerInside, float dt)
    {
        float targetX = pointerInside ? ndcX * 0.42f : 0f;
        float targetY = baseCamPos.Y + (pointerInside ? ndcY * 0.24f : 0f);
        float lerp = MathF.Min(1f, dt * 4.2f);
        camPos.X += (targetX - camPos.X) * lerp;
        camPos.Y += (targetY - camPos.Y) * lerp;
        camPos.Z = baseCamPos.Z;

        Matrix4x4 view = Matrix4x4.CreateLookAt(camPos, new Vector3(0f, -0.06f, 0f), Vector3.UnitY);
        Matrix4x4 proj = Matrix4x4.CreatePerspectiveFieldOfView(32f * MathF.PI / 180f, EffectiveAspect, 0.1f, 60f);
        viewProj = view * proj;
        Matrix4x4.Invert(viewProj, out invViewProj);
    }

    void GetCameraRay(float ndcX, float ndcY, out Vector3 origin, out Vector3 dir)
    {
        Vector4 nearClip = Vector4.Transform(new Vector4(ndcX, ndcY, 0f, 1f), invViewProj);
        Vector4 farClip = Vector4.Transform(new Vector4(ndcX, ndcY, 1f, 1f), invViewProj);
        Vector3 nearPt = new(nearClip.X / nearClip.W, nearClip.Y / nearClip.W, nearClip.Z / nearClip.W);
        Vector3 farPt = new(farClip.X / farClip.W, farClip.Y / farClip.W, farClip.Z / farClip.W);
        origin = nearPt;
        dir = SafeNormalize(farPt - nearPt, -Vector3.UnitZ);
    }

    static bool RaySphereIntersect(Vector3 origin, Vector3 dir, Vector3 center, float radius)
    {
        Vector3 oc = origin - center;
        float b = Vector3.Dot(oc, dir);
        float c = Vector3.Dot(oc, oc) - radius * radius;
        return b * b - c >= 0f;
    }

    // ---------------------------------------------------------------------
    // Physics: Food, Big Koi, Small Fish, Environment
    // ---------------------------------------------------------------------
    void UpdateFoodPellets(float dt, float t)
    {
        long now = Environment.TickCount64;
        if (now >= nextAutoFeedAt)
        {
            if (pellets.Count < 3) DropFood(null, null, 7 + Random.Shared.Next(3), automatic: true);
            nextAutoFeedAt = now + Random.Shared.Next(180_000, 300_001);
        }

        for (int i = pellets.Count - 1; i >= 0; i--)
        {
            var p = pellets[i];
            if (p.Eaten) { pellets.RemoveAt(i); continue; }
            p.Age += dt;

            if (!p.InWater)
            {
                p.Vel.Y -= 8.2f * dt;
                p.Pos += p.Vel * dt;
                if (p.Pos.Y <= WaterY)
                {
                    p.Pos.Y = WaterY - 0.04f;
                    p.InWater = true;
                    p.Vel = new Vector3(p.Vel.X * 0.35f, p.Floating ? 0f : -1.15f, p.Vel.Z * 0.35f);
                    SpawnRipple(p.Pos.X, p.Pos.Z, 1.35f, 0.88f);
                    pendingRipples.Add(new PendingRipple { X = p.Pos.X, Z = p.Pos.Z, Delay = 0.16f, MaxScale = 1.02f, Opacity = 0.68f });
                    SpawnSplash(p.Pos.X, p.Pos.Z, 3);
                    SpawnBubble(p.Pos.X, WaterY - 0.06f, p.Pos.Z, 0.018f, 0.45f, 1.0f);
                }
            }
            else
            {
                if (p.Floating)
                {
                    float surfaceY = WaterY - 0.04f + MathF.Sin(t * 1.4f + p.WobblePhase) * 0.015f;
                    // Buoyancy restores the surface gently, so mouth suction can still pull a crumb under.
                    p.Pos.Y += (surfaceY - p.Pos.Y) * MathF.Min(1f, dt * 4f);
                    p.Vel.Y = 0f;
                }
                else
                {
                    p.Vel.Y += (-p.SinkSpeed - p.Vel.Y) * MathF.Min(1f, dt * 3.8f);
                    p.Pos.Y += p.Vel.Y * dt;
                }
                // Each floating crumb drifts with the current instead of merely
                // wobbling back and forth around its landing position.
                float driftSpeed = p.Floating ? 0.025f + (0.5f + 0.5f * MathF.Sin(p.WobblePhase * 1.7f)) * 0.015f : 0f;
                float driftX = MathF.Cos(p.WobblePhase) * driftSpeed;
                float driftZ = MathF.Sin(p.WobblePhase) * driftSpeed;
                p.Pos.X += (p.Vel.X + driftX + MathF.Sin(t * 1.6f + p.WobblePhase) * 0.11f + windBias * 0.12f) * dt;
                p.Pos.Z += (p.Vel.Z + driftZ + MathF.Cos(t * 1.4f + p.WobblePhase) * 0.09f) * dt;
                float drag = MathF.Pow(0.96f, dt * 60f);
                p.Vel.X *= drag;
                p.Vel.Z *= drag;
                if (p.Pos.Y <= FloorY + 0.52f) { p.Pos.Y = FloorY + 0.52f; p.Vel.Y = 0f; }
                if (p.Age > 20f) pellets.RemoveAt(i);
            }
        }
    }

    void ConsumePellet(FoodPellet pellet, Vector3 eaterPos, bool isBig)
    {
        if (pellet.Eaten || (!isBig && pellet.Batch?.CanSmallFishEat(bigKois.Count == 1, pellet.Age) == false)) return;
        if (isBig)
        {
            pellet.Batch?.RecordLargeFishMeal();
            bigFeedStreak++;
            bigFeedStreakDecay = 12f;
            int satietyThreshold = Math.Max(4, bigKois.Count * 3);
            if (bigFeedStreak >= satietyThreshold)
            {
                bigSatietyTimer = 7.5f;
                bigFeedStreak = 0;
            }
        }
        pellet.Eaten = true;
        pellets.Remove(pellet);

        int bCount = isBig ? (bigSatietyTimer > 6.5f ? 9 : 5) : 2;
        for (int b = 0; b < bCount; b++)
        {
            SpawnBubble(
                eaterPos.X + (RandFloat() - 0.5f) * 0.24f,
                eaterPos.Y + (RandFloat() - 0.5f) * 0.14f,
                eaterPos.Z + (RandFloat() - 0.5f) * 0.24f,
                0.016f + RandFloat() * 0.022f,
                0.55f + RandFloat() * 0.35f,
                1.8f);
        }
        if (pellet.Pos.Y > WaterY - 0.55f)
            SpawnRipple(pellet.Pos.X, pellet.Pos.Z, isBig ? 1.6f : 0.95f, 0.58f);
    }

    FoodPellet? FindNearestSmallFishFood(Vector3 pos, out float bestDist)
    {
        FoodPellet? best = null;
        bestDist = float.PositiveInfinity;
        for (int i = 0; i < pellets.Count; i++)
        {
            var p = pellets[i];
            if (p.Eaten || !p.InWater || p.Batch?.CanSmallFishEat(bigKois.Count == 1, p.Age) == false) continue;
            float d = Vector3.Distance(pos, p.Pos);
            if (d < bestDist) { bestDist = d; best = p; }
        }
        return best;
    }

    FoodPellet? SelectBigKoiFood(BigKoiState koi, out float foodDist)
    {
        FoodPellet? current = koi.FeedTarget;
        if (current != null && (current.Eaten || !current.InWater || !pellets.Contains(current)
            || current == koi.BlockedFeedTarget || !CanReachFood(koi, current)))
            current = koi.FeedTarget = null;

        float currentDist = current != null ? Vector3.Distance(koi.Pos, current.Pos) : float.PositiveInfinity;
        if (koi.FeedCooldown > 0f || bigSatietyTimer > 0f || koi.State == KoiBehavior.Flee)
        {
            koi.FeedTarget = null;
            foodDist = float.PositiveInfinity;
            return null;
        }
        if (current != null)
        {
            foreach (var other in bigKois)
            {
                if (ReferenceEquals(other, koi) || other.FeedTarget != current
                    || other.State == KoiBehavior.Flee || other.EscapeTimer > 0f || other.FeedCooldown > 0f) continue;
                current = koi.FeedTarget = null;
                currentDist = float.PositiveInfinity;
                break;
            }
        }
        FoodPellet? best = null;
        float bestScore = float.PositiveInfinity;
        float bestRawDist = float.PositiveInfinity;

        for (int i = 0; i < pellets.Count; i++)
        {
            var p = pellets[i];
            if (p.Eaten || !p.InWater || p == koi.BlockedFeedTarget || !CanReachFood(koi, p)) continue;
            Vector3 toP = p.Pos - koi.Pos;
            float d = toP.Length();
            float forwardDot = d > 0.001f ? Vector3.Dot(koi.SmoothDir, toP / d) : 1f;
            // Prefer pellets ahead of the koi so it sweeps forward in smooth arcs instead of snapping 180 deg.
            float score = d * (1.28f - 0.38f * forwardDot);
            // Avoid head-on collisions over the same crumb if another big koi is already closer to it.
            for (int bi = 0; bi < bigKois.Count; bi++)
            {
                var other = bigKois[bi];
                if (ReferenceEquals(other, koi) || other.FeedTarget != p
                    || other.State == KoiBehavior.Flee || other.EscapeTimer > 0f) continue;
                score = float.PositiveInfinity;
                break;
            }
            if (score < bestScore)
            {
                bestScore = score;
                bestRawDist = d;
                best = p;
            }
        }

        if (current != null)
        {
            // Keep target locked unless another pellet ahead is substantially closer (prevents left/right jitter).
            if (best == null || best == current || bestRawDist >= currentDist * 0.65f)
            {
                foodDist = currentDist;
                return current;
            }
        }

        if (koi.FeedTarget != best)
        {
            koi.FeedStallTimer = 0f;
            koi.BestMouthDistance = float.PositiveInfinity;
        }
        koi.FeedTarget = best;
        foodDist = bestRawDist;
        return best;
    }

    Vector3 FoodApproachDirection(BigKoiState koi, FoodPellet food)
    {
        Vector3 delta = food.Pos - koi.Pos;
        Vector3 horizontal = SafeNormalize(new Vector3(delta.X, 0f, delta.Z),
            SafeNormalize(new Vector3(koi.SmoothDir.X, 0f, koi.SmoothDir.Z), Vector3.UnitX));
        // Floating crumbs are approached nose-up from below the water surface.
        float pitch = Math.Clamp(MathF.Atan2(delta.Y, MathF.Sqrt(delta.X * delta.X + delta.Z * delta.Z)),
            food.Floating ? 0.08f : -MathF.Asin(0.28f), MathF.Asin(0.28f));
        return horizontal * MathF.Cos(pitch) + Vector3.UnitY * MathF.Sin(pitch);
    }

    bool CanReachFood(BigKoiState koi, FoodPellet food)
    {
        float scale = koi.Scale > 0.01f ? koi.Scale : (fishScale > 0.01f ? fishScale : 0.5f);
        Vector3 approach = FoodApproachDirection(koi, food);
        Vector3 center = food.Pos - approach * (1.04f * scale);
        Vector3 velocity = Vector3.Zero;
        ClampPositionToTank(ref center, ref velocity, approach, koi.BodyLen * 0.5f * scale,
            koi.TailLen * scale, 0.38f * scale);
        // Only pursue crumbs the mouth can reach without pushing the body through glass or scenery.
        float reach = 0.42f * MathF.Max(0.80f, scale) + food.Radius;
        return Vector3.Distance(center + approach * (1.04f * scale), food.Pos) < reach
            && !IsInsideAnyRock(center, koi.BodyLen * 0.5f * scale * MathF.Abs(approach.X) + 0.10f,
                0.34f * scale, koi.BodyLen * 0.5f * scale * MathF.Abs(approach.Z) + 0.10f);
    }

    void StartleBigKoi(BigKoiState koi, Vector3 cursorWorld)
    {
        bool wasCalm = koi.FleeEnergy < 0.25f;
        koi.FleeEnergy = 1.0f;
        koi.State = KoiBehavior.Flee;

        if (wasCalm || koi.FleeBurstTimer <= 0f)
        {
            Vector3 away = koi.Pos - cursorWorld;
            if (away.LengthSquared() < 0.01f)
                away = new Vector3(RandFloat() - 0.5f, RandFloat() - 0.5f, RandFloat() - 0.5f);
            away = SafeNormalize(away, Vector3.UnitX);

            Vector3 esc = SafeNormalize(new Vector3(
                away.X + (RandFloat() - 0.5f) * 1.3f,
                away.Y + (RandFloat() - 0.5f) * 0.7f,
                (RandFloat() - 0.5f) * 1.4f), Vector3.UnitX);
            koi.FleeTarget = new Vector3(
                Math.Clamp(koi.Pos.X + esc.X * 3.8f, -SwimHalfW + 1.2f, SwimHalfW - 1.2f),
                Math.Clamp(koi.Pos.Y + esc.Y * 3.8f, SwimMinY + 0.55f, SwimMaxY - 0.55f),
                Math.Clamp(koi.Pos.Z + esc.Z * 3.8f, -SwimHalfD + 0.75f, SwimHalfD - 0.75f));
            koi.FleeBurstTimer = 0.85f + RandFloat() * 0.45f;

            if (wasCalm) koi.Vel += esc * 2.4f;
            for (int i = 0; i < 5; i++)
            {
                SpawnBubble(
                    koi.Pos.X - koi.Dir.X * 0.75f + (RandFloat() - 0.5f) * 0.3f,
                    koi.Pos.Y + (RandFloat() - 0.5f) * 0.25f,
                    koi.Pos.Z - koi.Dir.Z * 0.75f + (RandFloat() - 0.5f) * 0.3f,
                    0.018f + RandFloat() * 0.026f, 0.65f + RandFloat() * 0.45f, 2.0f);
            }
        }
    }

    void UpdateKoiCuriosity(float dt, bool pointerInside, Vector2 pointer)
    {
        curiosityCooldown = MathF.Max(0f, curiosityCooldown - dt);
        if (!pointerInside || Vector2.DistanceSquared(pointer, hoverAnchor) > 0.008f)
        {
            hoverAnchor = pointer;
            hoverStillTime = 0f;
            hoverConsumed = false;
            curiousKoi = null;
        }
        if (!pointerInside || pellets.Count > 0)
        {
            curiousKoi = null;
            return;
        }

        hoverStillTime += dt;
        if (curiousKoi != null && (!bigKois.Contains(curiousKoi) || (hoverStillTime > 5.4f && curiosityPauseRemaining <= 0f)))
            curiousKoi = null;
        if (curiousKoi != null && curiosityPauseRemaining > 0f)
        {
            curiosityPauseRemaining -= dt;
            if (curiosityPauseRemaining <= 0f) curiousKoi = null;
        }
        if (hoverConsumed || curiosityCooldown > 0f || hoverStillTime > 1.4f)
            return;

        GetCameraRay(pointer.X, pointer.Y, out Vector3 origin, out Vector3 direction);
        float nearestDepth = float.PositiveInfinity;
        float anticipation = hungerAnticipation;
        float pickRadiusScale = 1.30f + anticipation * 2.20f;
        foreach (var koi in bigKois)
        {
            float depth = Vector3.Dot(koi.Pos - origin, direction);
            if (depth <= 0f || depth >= nearestDepth || koi.State != KoiBehavior.Cruise
                || !RaySphereIntersect(origin, direction, koi.Pos, pickRadiusScale * MathF.Max(0.5f, koi.Scale)))
                continue;
            curiousKoi = koi;
            nearestDepth = depth;
        }
        if (curiousKoi == null) return;

        hoverConsumed = true;
        hoverStillTime = 0f;
        curiosityCooldown = MathF.Max(2.2f, 6f - anticipation * 3.5f);
        var fish = curiousKoi;
        Vector3 hoverPoint = origin + direction * nearestDepth;
        float side = hoverAnchor.X > 0f ? -1f : 1f;
        curiosityPauseRemaining = 0f;
        float sideOffset = MathF.Max(0.18f, 0.7f - familiarity * 0.37f - anticipation * 0.25f);
        curiosityTarget = new Vector3(
            Math.Clamp(hoverPoint.X + side * sideOffset, -SwimHalfW + 1.1f, SwimHalfW - 1.1f),
            Math.Clamp(hoverPoint.Y - 0.12f + anticipation * 0.28f, SwimMinY + 0.55f, SwimMaxY - 0.35f),
            Math.Clamp(hoverPoint.Z + 0.45f + familiarity * 0.25f + anticipation * 0.22f, -SwimHalfD + 0.65f, SwimHalfD - 0.65f));
        if (familiarity > 0f || anticipation > 0f)
        {
            // A pause near the glass must still be inside the normal cruise steering margins.
            curiosityTarget = Vector3.Clamp(curiosityTarget,
                new Vector3(-SwimHalfW + 1.85f, SwimMinY + 0.68f, -SwimHalfD + 1.05f),
                new Vector3(SwimHalfW - 1.85f, SwimMaxY - 0.68f, SwimHalfD - 1.05f));
        }
        if (anticipation < 0.45f)
        {
            StartleBigKoi(fish, hoverPoint);
            fish.FleeEnergy = MathF.Max(0.10f, (0.55f - familiarity * 0.33f) * (1f - anticipation * 0.75f));
            fish.Vel *= 0.72f - familiarity * 0.30f;
        }
    }

    void UpdateBigKoi(float dt, float t, bool pointerInside, float ndcX, float ndcY)
    {
        RefreshHungrySelection();
        imitationCooldown = MathF.Max(0f, imitationCooldown - dt);
        for (int i = 0; i < bigKois.Count; i++)
        {
            if (i == HungryFishIndex && hungryFishAway) continue;
            var koi = bigKois[i];
            if (koi.TargetScale > 0.01f && MathF.Abs(koi.Scale - koi.TargetScale) > 0.002f)
                koi.Scale += (koi.TargetScale - koi.Scale) * MathF.Min(1f, dt * 3.4f);
            Vector3 previousHeading = koi.SmoothDir;
            float previousTurnSpeed = MathF.Abs(koi.YawRate);
            UpdateSingleBigKoi(koi, i, dt, t, pointerInside, ndcX, ndcY);
            if (bigKois.Count == 1 && koi.State == KoiBehavior.Cruise && imitationCooldown == 0f
                && previousTurnSpeed <= 0.92f && MathF.Abs(koi.YawRate) > 0.92f)
                CueSmallFishTurn(koi, previousHeading);
        }

        // Hard non-penetration & velocity-deflection pass so big koi never collide head-on or clip through each other.
        int count = bigKois.Count;
        if (count < 2) return;
        for (int iter = 0; iter < 2; iter++)
        {
            for (int i = 0; i < count; i++)
            {
                if (i == HungryFishIndex && hungryFishAway) continue;
                var a = bigKois[i];
                float sA = a.Scale > 0.01f ? a.Scale : 0.5f;
                for (int j = i + 1; j < count; j++)
                {
                    if (j == HungryFishIndex && hungryFishAway) continue;
                    var b = bigKois[j];
                    float sB = b.Scale > 0.01f ? b.Scale : 0.5f;
                    Vector3 delta = a.Pos - b.Pos;
                    float distSq = delta.LengthSquared();
                    float hardDist = (sA + sB) * 1.28f;
                    if (distSq >= hardDist * hardDist) continue;

                    float dist = MathF.Sqrt(distSq);
                    Vector3 normal = dist > 0.001f
                        ? delta / dist
                        : new Vector3(i % 2 == 0 ? 1f : -1f, 0.25f, 0.35f);
                    normal = SafeNormalize(normal, Vector3.UnitX);

                    float push = (hardDist - dist) * 0.52f;
                    a.Pos += normal * push;
                    b.Pos -= normal * push;

                    // Remove closing velocity without injecting a tangential impulse every frame.
                    // Repeated opposite lateral impulses make a pair orbit its common center.
                    Vector3 relVel = a.Vel - b.Vel;
                    float closing = Vector3.Dot(relVel, normal);
                    if (closing < 0f)
                    {
                        Vector3 impulse = normal * (-closing * 0.65f);
                        a.Vel += impulse;
                        b.Vel -= impulse;
                    }

                    EnforceTankRebound(ref a.Pos, ref a.Vel, a.SmoothDir, ref a.FleeTarget, ref a.WanderTarget, a.BodyLen * 0.5f * sA, a.TailLen * sA, 0.38f * sA, isBig: true);
                    EnforceTankRebound(ref b.Pos, ref b.Vel, b.SmoothDir, ref b.FleeTarget, ref b.WanderTarget, b.BodyLen * 0.5f * sB, b.TailLen * sB, 0.38f * sB, isBig: true);
                }
            }
        }
        // Pair separation can push a fish upward after its individual update.
        foreach (var koi in bigKois)
        {
            if (hungryFishAway && ReferenceEquals(koi, bigKois[HungryFishIndex])) continue;
            float scale = koi.Scale > 0.01f ? koi.Scale : 0.5f;
            ClampPositionToTank(ref koi.Pos, ref koi.Vel, koi.SmoothDir, koi.BodyLen * 0.5f * scale,
                koi.TailLen * scale, 0.38f * scale);
        }
    }

    void UpdateSingleBigKoi(BigKoiState koi, int koiIndex, float dt, float t, bool pointerInside, float ndcX, float ndcY)
    {
        float koiScale = koi.Scale > 0.01f ? koi.Scale : (fishScale > 0.01f ? fishScale : 0.5f);
        if (koiIndex == HungryFishIndex && breachApproachActive && breachExitIntent == Koi3DExitIntent.FollowCursor)
        {
            koi.BreachRecoveryTimer = koi.FleeEnergy = 0f;
            if (koi.State == KoiBehavior.Flee) koi.State = KoiBehavior.Cruise;
        }
        ClampPositionToTank(ref koi.Pos, ref koi.Vel, koi.SmoothDir, koi.BodyLen * 0.5f * koiScale,
            koi.TailLen * koiScale, 0.38f * koiScale);
        koi.FeedCooldown = MathF.Max(0f, koi.FeedCooldown - dt);
        koi.BreachRecoveryTimer = MathF.Max(0f, koi.BreachRecoveryTimer - dt);
        if (koi.BreachRecoveryTimer <= 0f) koi.CursorReturnTarget = null;
        if (koi.CursorReturnTarget is Vector3 reachedTarget && Vector3.DistanceSquared(koi.Pos, reachedTarget) < 0.16f)
        {
            // A top-edge hover can produce a nearby safe target. Once reached,
            // resume swimming instead of overshooting and turning back upward.
            koi.CursorReturnTarget = null;
            koi.BreachRecoveryTimer = 0f;
        }
        koi.EscapeTimer = breachApproachActive ? 0f : MathF.Max(0f, koi.EscapeTimer - dt);
        if (Vector3.DistanceSquared(koi.Pos, koi.ProgressAnchor) > 0.22f * 0.22f)
        {
            koi.ProgressAnchor = koi.Pos;
            koi.NoProgressTimer = 0f;
        }
        else koi.NoProgressTimer += dt;
        if (koi.NoProgressTimer > 3.5f && (koi.State != KoiBehavior.Cruise || koi.EdgePauseTimer <= 0f)
            && !breachApproachActive)
        {
            // Escape a glass/scenery/colony deadlock instead of repeatedly pressing against it.
            koi.EscapeDirection = SafeNormalize(new Vector3(-koi.Pos.X * 0.65f, -koi.Pos.Y * 0.8f,
                -0.8f - koi.Pos.Z), Vector3.UnitX);
            koi.EscapeTimer = 1.5f;
            koi.NoProgressTimer = 0f;
            koi.BlockedFeedTarget = koi.FeedTarget;
            koi.FeedTarget = null;
            koi.WanderTarget = new Vector3(0f, 0f, -0.8f);
            koi.WanderTimer = 2.5f;
        }
        Vector3 cursorWorld = Vector3.Zero;
        if (pointerInside)
        {
            GetCameraRay(ndcX, ndcY, out Vector3 rOrig, out Vector3 rDir);
            if (MathF.Abs(rDir.Z) > 0.001f)
            {
                float tPlane = (koi.Pos.Z - rOrig.Z) / rDir.Z;
                cursorWorld = rOrig + rDir * Math.Clamp(tPlane, 1f, 30f);
            }
        }

        if (koi.FleeEnergy > 0f)
        {
            koi.FleeEnergy = MathF.Max(0f, koi.FleeEnergy - dt * 0.56f);
            if (koi.FleeEnergy <= 0.08f && koi.State == KoiBehavior.Flee)
            {
                koi.State = KoiBehavior.Cruise;
                koi.WanderTarget = PickRandomTankPoint(0.65f, 0.35f, 0.55f);
            }
        }

        FoodPellet? nearestFood = koi.EscapeTimer > 0f || koi.BreachRecoveryTimer > 0f
            || (koiIndex == HungryFishIndex && breachApproachActive) ? null : SelectBigKoiFood(koi, out _);
        if (koi.State != KoiBehavior.Flee)
        {
            if (nearestFood != null)
            {
                koi.State = KoiBehavior.Feed;
                koi.EdgePauseTimer = 0f;
            }
            else if (koi.State == KoiBehavior.Feed) koi.State = KoiBehavior.Cruise;
        }

        float targetSpeed = 1.12f, steerResp = 2.2f;
        bool pausingAtGlass = false;
        Vector3? feedingHeading = null;
        Vector3 desired;
        koi.MouthOpen = 0f;

        if (koi.BreachRecoveryTimer > 0f)
        {
            desired = koi.CursorReturnTarget is Vector3 returnTarget
                ? Koi3DInteractionMotion.CursorReturnHeading(koi.Pos, returnTarget, koi.SmoothDir)
                : SafeNormalize(new Vector3(MathF.Cos(koi.Yaw) * 0.65f, -0.70f, -0.15f), -Vector3.UnitY);
            targetSpeed = 1.65f;
            steerResp = 4.2f;
        }
        else if (koi.State == KoiBehavior.Flee)
        {
            koi.FleeBurstTimer -= dt;
            if (Vector3.Distance(koi.Pos, koi.FleeTarget) < 1.2f || koi.FleeBurstTimer <= 0f)
            {
                Vector3 farCorner = PickRandomTankPoint(0.60f, 0.32f, 0.55f);
                if (pointerInside && Vector3.Distance(farCorner, cursorWorld) < 2.4f)
                    farCorner.X = -MathF.Sign(cursorWorld.X == 0f ? 1f : cursorWorld.X) * (1.8f + RandFloat() * 1.2f);
                koi.FleeTarget = farCorner;
                koi.FleeBurstTimer = 0.80f + RandFloat() * 0.45f;
            }
            Vector3 toFlee = koi.FleeTarget - koi.Pos;
            Vector3 fleeDir = toFlee.LengthSquared() > 0.0001f ? Vector3.Normalize(toFlee) : koi.SmoothDir;
            desired = Vector3.Dot(koi.SmoothDir, fleeDir) < 0.0f
                ? koi.SmoothDir * 0.55f + fleeDir * 0.90f
                : fleeDir;
            targetSpeed = 2.4f + koi.FleeEnergy * 2.2f;
            steerResp = 3.6f;

            koi.BubbleTimer -= dt;
            if (koi.BubbleTimer <= 0f)
            {
                koi.BubbleTimer = 0.09f;
                SpawnBubble(koi.Pos.X - koi.Dir.X * 0.9f, koi.Pos.Y + (RandFloat() - 0.5f) * 0.18f, koi.Pos.Z - koi.Dir.Z * 0.9f, 0.016f + RandFloat() * 0.018f, 0.55f, 1.6f);
            }
        }
        else if (koi.State == KoiBehavior.Feed && nearestFood != null)
        {
            Vector3 approach = FoodApproachDirection(koi, nearestFood);
            feedingHeading = approach;
            float align = Vector3.Dot(koi.SmoothDir, approach);
            // Aim the mouth at the crumb, rather than driving the body center through it.
            // Brake while turning and on arrival; a minimum forward speed creates a perpetual orbit.
            Vector3 centerTarget = nearestFood.Pos - approach * (1.04f * koiScale);
            Vector3 unusedVelocity = Vector3.Zero;
            ClampPositionToTank(ref centerTarget, ref unusedVelocity, approach, koi.BodyLen * 0.5f * koiScale,
                koi.TailLen * koiScale, 0.38f * koiScale);
            desired = centerTarget - koi.Pos;
            targetSpeed = MathF.Min(2.55f, desired.Length() * 2.2f);
            targetSpeed *= Math.Clamp((align + 0.15f) / 0.95f, 0.08f, 1f);
            steerResp = 5.5f;
            pausingAtGlass = true;

            if (koi.GulpTimer > 0.14f)
            {
                // Brief forward glide right after swallowing so switching to the next pellet never twitches.
                feedingHeading = null;
                desired = koi.SmoothDir;
                targetSpeed = 0.65f;
                steerResp = 2.4f;
            }

            Vector3 mouthPos = koi.Pos + koi.SmoothDir * (1.04f * koiScale);
            float mouthDist = Vector3.Distance(mouthPos, nearestFood.Pos);
            if (mouthDist < 1.45f)
                koi.MouthOpen = Math.Clamp((1.45f - mouthDist) / 0.80f, 0f, 1f);

            // Pull food into the lips only after the visible mouth is close and facing it.
            float suctionRadius = 0.54f * MathF.Max(0.80f, koiScale);
            bool inFrontOfMouth = Vector3.Dot(koi.SmoothDir, SafeNormalize(nearestFood.Pos - koi.Pos, koi.SmoothDir)) > 0.25f;
            if (mouthDist < suctionRadius && inFrontOfMouth)
            {
                float pull = MathF.Min(1f, dt * 15.0f);
                nearestFood.Pos = Vector3.Lerp(nearestFood.Pos, mouthPos, pull);
                nearestFood.Vel = Vector3.Zero;
                mouthDist = Vector3.Distance(mouthPos, nearestFood.Pos);
            }
            if (mouthDist < 0.24f * MathF.Max(0.80f, koiScale) + nearestFood.Radius)
            {
                ConsumePellet(nearestFood, mouthPos, isBig: true);
                koi.FeedTarget = null;
                koi.GulpTimer = 0.30f;
                koi.FeedCooldown = 2f;
                koi.WanderTarget = koi.Pos + koi.SmoothDir * 3f;
                Vector3 coastVelocity = Vector3.Zero;
                ClampPositionToTank(ref koi.WanderTarget, ref coastVelocity, koi.SmoothDir,
                    koi.BodyLen * 0.5f * koiScale, koi.TailLen * koiScale, 0.38f * koiScale);
                koi.WanderTimer = 2f;
                for (int b = 0; b < 2; b++)
                {
                    SpawnBubble(
                        mouthPos.X + (RandFloat() - 0.5f) * 0.14f,
                        mouthPos.Y + 0.04f + b * 0.05f,
                        mouthPos.Z + (RandFloat() - 0.5f) * 0.14f,
                        0.015f + RandFloat() * 0.014f, 0.48f, 1.35f);
                }
            }
            else
            {
                if (mouthDist < koi.BestMouthDistance - 0.06f)
                {
                    koi.BestMouthDistance = mouthDist;
                    koi.FeedStallTimer = 0f;
                }
                else koi.FeedStallTimer += dt;
                if (koi.FeedStallTimer > 3f)
                {
                    // A sibling or scenery can block an otherwise valid approach. Resume swimming.
                    koi.BlockedFeedTarget = nearestFood;
                    koi.FeedTarget = null;
                    koi.State = KoiBehavior.Cruise;
                    feedingHeading = null;
                    koi.WanderTarget = PickRandomTankPoint(0.85f, 0.45f, 0.65f);
                    koi.WanderTimer = 2f;
                    desired = koi.WanderTarget - koi.Pos;
                    targetSpeed = 1.12f;
                }
            }
        }
        else if (ReferenceEquals(koi, curiousKoi) && !(koiIndex == HungryFishIndex && breachApproachActive))
        {
            desired = curiosityTarget - koi.Pos;
            float distance = desired.Length();
            targetSpeed = Math.Clamp(distance * 0.9f, 0.42f, 1.42f);
            // Brake within reach at every growth stage. Larger koi cannot approach as
            // closely because their body and fins need more clearance from the glass.
            if (curiosityPauseRemaining > 0f || distance < 0.45f)
            {
                if (familiarity > 0f)
                {
                    if (curiosityPauseRemaining <= 0f) curiosityPauseRemaining = 0.65f * familiarity;
                    pausingAtGlass = true;
                    targetSpeed = 0f;
                    steerResp = 6f;
                }
                else
                {
                    desired = koi.SmoothDir;
                    curiousKoi = null;
                }
            }
        }
        else if (koiIndex == HungryFishIndex && breachApproachActive && !hungryFishAway)
        {
            if (UpdateBreachApproach(koi, koiScale, dt, out desired, out targetSpeed, out Vector3 exitHeading)) return;
            feedingHeading = exitHeading;
            steerResp = 6f;
            pausingAtGlass = true;
        }
        else
        {
            koi.EdgeCooldown = MathF.Max(0f, koi.EdgeCooldown - dt);
            koi.EdgeTurnBoostTimer = MathF.Max(0f, koi.EdgeTurnBoostTimer - dt);
            koi.WanderTimer -= dt;
            if (koi.EdgePauseTimer > 0f)
            {
                koi.EdgePauseTimer -= dt;
                pausingAtGlass = true;
                desired = koi.WanderTarget - koi.Pos;
                targetSpeed = 0.16f;
                steerResp = 2.8f;
                if (koi.EdgePauseTimer <= 0f)
                {
                    koi.EdgeTurnBoostTimer = 0.50f;
                    koi.SwimEffort = MathF.Max(koi.SwimEffort, 1.38f);
                }
            }
            else
            {
                if (koi.WanderTimer <= 0f || Vector3.Distance(koi.Pos, koi.WanderTarget) < 1.05f)
                {
                    Vector3 nextTarget = PickRandomTankPoint(0.55f, 0.30f, 0.50f);
                    // Natural multi-fish vertical layering: larger adults prefer mid-lower water, smaller fry prefer mid-upper water
                    if (bigKois.Count >= 3)
                    {
                        float layerBias = koiScale >= 0.88f ? -0.38f : (koiScale <= 0.65f ? 0.36f : ((koiIndex % 2 == 0 ? 0.16f : -0.16f)));
                        nextTarget.Y = Math.Clamp(nextTarget.Y * 0.90f + layerBias, SwimMinY + 0.30f, SwimMaxY - 0.30f);
                    }
                    koi.WanderTarget = nextTarget;
                    koi.WanderTimer = 3.6f + RandFloat() * 3.2f;
                }
                desired = koi.WanderTarget - koi.Pos;
            // Young fry gently trail behind the nearest larger adult parent's tail for lifelike family schooling.
            if (bigKois.Count >= 2 && koiScale < 0.78f)
            {
                BigKoiState? parent = null;
                float bestParentDist = float.PositiveInfinity;
                for (int pi = 0; pi < bigKois.Count; pi++)
                {
                    if (pi == koiIndex || (pi == HungryFishIndex && hungryFishAway)) continue;
                    var cand = bigKois[pi];
                    float cScale = cand.Scale > 0.01f ? cand.Scale : 0.5f;
                    if (cScale < koiScale + 0.14f) continue;
                    float pd = Vector3.Distance(koi.Pos, cand.Pos);
                    if (pd < bestParentDist) { bestParentDist = pd; parent = cand; }
                }
                if (parent != null && parent.State == KoiBehavior.Cruise && bestParentDist < 4.5f
                    && bestParentDist > (koiScale + parent.Scale) * 1.6f)
                {
                    float pScale = parent.Scale > 0.01f ? parent.Scale : 0.95f;
                    // Keep the follow point outside the parent's collision radius.
                    float followDistance = (pScale + koiScale) * 1.28f + 0.5f;
                    Vector3 followSpot = parent.Pos - parent.SmoothDir * followDistance;
                    Vector3 toFollow = followSpot - koi.Pos;
                    if (toFollow.LengthSquared() > 0.16f)
                        desired += Vector3.Normalize(toFollow) * 0.45f + parent.SmoothDir * 0.20f;
                }
            }
                float glidePulse = 0.5f + 0.5f * MathF.Sin(t * 0.92f + MathF.Sin(t * 0.37f) * 1.4f);
                float turnBoost = koi.EdgeTurnBoostTimer > 0f ? 0.55f : 0f;
                targetSpeed = 0.82f + glidePulse * 0.60f + turnBoost;
                steerResp = koi.EdgeTurnBoostTimer > 0f ? 2.85f : 1.95f;
            }
        }

        if (koi.GulpTimer > 0f)
        {
            koi.GulpTimer -= dt;
            koi.MouthOpen = MathF.Max(koi.MouthOpen, MathF.Sin(Math.Clamp(koi.GulpTimer / 0.30f, 0f, 1f) * MathF.PI));
        }

        if (koi.Variant is 4 or 5)
        {
            koi.StardustTimer -= dt;
            bool pearlGold = koi.Variant == 4;
            float turnSpeed = MathF.Abs(koi.YawRate);
            bool turnFlash = !koi.GoldTurnActive && turnSpeed > 0.85f;
            if (turnFlash) koi.GoldTurnActive = true;
            else if (turnSpeed < 0.38f) koi.GoldTurnActive = false;
            if (turnFlash || koi.StardustTimer <= 0f)
            {
                // Sparse, graceful celestial starlight drifting off the upper veil fins & wide aura
                koi.StardustTimer = pearlGold ? 0.16f + RandFloat() * 0.12f : 0.19f + RandFloat() * 0.13f;
                Vector3 sideAxis = Vector3.Cross(koi.SmoothDir, Vector3.UnitY);
                if (sideAxis.LengthSquared() < 0.0001f) sideAxis = Vector3.UnitX;
                else sideAxis = Vector3.Normalize(sideAxis);
                int dustCount = turnFlash ? 2 : 1;
                for (int sd = 0; sd < dustCount; sd++)
                {
                    float along = (RandFloat() - 0.55f) * koi.BodyLen * 0.85f * koiScale;
                    float lateral = (RandFloat() - 0.5f) * 0.72f * koiScale;
                    float lift = (0.06f + RandFloat() * 0.34f) * koiScale;
                    Vector3 p = koi.Pos + koi.SmoothDir * along + sideAxis * lateral + new Vector3(0f, lift, 0f);
                    float radius = turnFlash ? 0.048f : (0.028f + RandFloat() * 0.016f);
                    SpawnStardust(p.X, p.Y, p.Z, radius, pearlGold ? (byte)1 : (byte)0);
                }
            }
        }

        if (koi.EscapeTimer > 0f)
        {
            desired = koi.EscapeDirection;
            feedingHeading = null;
            pausingAtGlass = false;
            targetSpeed = 1.35f;
            steerResp = 5f;
        }
        if (desired.LengthSquared() > 0.0001f)
            desired = Vector3.Normalize(desired) * targetSpeed;
        for (int j = 0; j < bigKois.Count; j++)
        {
            if (j == HungryFishIndex && hungryFishAway) continue;
            if (j == koiIndex) continue;
            var sib = bigKois[j];
            float sibScale = sib.Scale > 0.01f ? sib.Scale : 0.5f;
            Vector3 diff = koi.Pos - sib.Pos;
            float d = diff.Length();
            float avoidDist = (koiScale + sibScale) * 1.45f + 0.12f;
            if (d < avoidDist && d > 0.005f)
            {
                Vector3 n = diff / d;
                float closeness = 1f - d / avoidDist;
                float closingSpeed = MathF.Max(0f, -Vector3.Dot(koi.Vel - sib.Vel, n));
                // Radial separation must not continuously spin the whole group around its center.
                // Never pin a sibling nose-first against the front glass (+Z).
                if (koi.Pos.Z > 0.65f && n.Z > 0f) n = SafeNormalize(new Vector3(n.X, n.Y, -0.35f), -Vector3.UnitZ);
                float vertNudge = (koiIndex < j ? 0.24f : -0.24f) * closeness;
                desired += n * (closeness * (1.6f + closingSpeed * 0.6f))
                         + new Vector3(0f, vertNudge, 0f);
            }
            else if (koi.State == KoiBehavior.Cruise && sib.State == KoiBehavior.Cruise && koi.Gender != sib.Gender
                && koi.EdgePauseTimer <= 0f && d >= avoidDist && d < avoidDist + 1.35f)
            {
                // Gentle opposite-gender pair-swim alignment & occasional playful bubbles
                desired += sib.SmoothDir * 0.42f;
                koi.PairSwimCooldown = MathF.Max(0f, koi.PairSwimCooldown - dt);
                if (koi.PairSwimCooldown <= 0f && Vector3.Dot(koi.SmoothDir, sib.SmoothDir) > 0.55f)
                {
                    koi.PairSwimCooldown = 5.5f + RandFloat() * 3.5f;
                    Vector3 mid = (koi.Pos + sib.Pos) * 0.5f;
                    // Delicate double bubbles + 2 soft warm shimmer motes between the paired koi
                    SpawnBubble(mid.X - 0.06f, mid.Y + 0.08f, mid.Z, 0.018f + RandFloat() * 0.010f, 0.52f, 1.6f);
                    SpawnBubble(mid.X + 0.07f, mid.Y + 0.13f, mid.Z, 0.013f + RandFloat() * 0.008f, 0.46f, 1.4f);
                    SpawnStardustWithVel(new Vector3(mid.X - 0.04f, mid.Y + 0.12f, mid.Z), new Vector3(-0.08f, 0.34f, 0f), 0.014f, 1.35f, tintMode: 1);
                    SpawnStardustWithVel(new Vector3(mid.X + 0.05f, mid.Y + 0.15f, mid.Z), new Vector3(0.08f, 0.38f, 0f), 0.012f, 1.25f, tintMode: 1);
                }
            }
        }
        desired += ComputeSoftWallSteer(koi.Pos, 0.55f, 0.32f, 0.55f, koi.State == KoiBehavior.Flee ? 4.4f : 1.85f);
        desired += ComputeRockAvoidSteer(koi.Pos, koi.Vel, 0.24f * koiScale, 0.18f * koiScale, 0.22f * koiScale, koi.State == KoiBehavior.Flee ? 3.8f : 1.95f);
        desired.X += windBias * 0.18f;
        ApplySideGlassSteer(koi, koiIndex, koiScale, dt, ref desired, ref feedingHeading);
        if (koi.EscapeTimer > 0f)
            desired = desired * 0.25f + koi.EscapeDirection * 3f;

        koi.Vel = Vector3.Lerp(koi.Vel, desired, MathF.Min(1f, steerResp * dt));
        float speed = koi.Vel.Length();
        float maxAllowed = koi.State == KoiBehavior.Flee ? 4.8f : (koi.State == KoiBehavior.Feed ? 3.2f : 1.48f);
        if (speed > maxAllowed) koi.Vel *= maxAllowed / speed;
        else if (!pausingAtGlass && speed < 0.36f && speed > 0.001f) koi.Vel *= 0.36f / speed;

        koi.Pos += koi.Vel * dt;
        if (koi.Vel.LengthSquared() > 0.0025f) koi.Dir = Vector3.Normalize(koi.Vel);
        Vector3 edgeNormal = Vector3.Zero;
        bool hitEdge = false;
        if (koiIndex == HungryFishIndex && breachApproachActive)
            ClampPositionToTank(ref koi.Pos, ref koi.Vel, koi.SmoothDir, koi.BodyLen * 0.5f * koiScale, koi.TailLen * koiScale, 0.38f * koiScale);
        else
            hitEdge = EnforceTankRebound(ref koi.Pos, ref koi.Vel, koi.SmoothDir, ref koi.FleeTarget, ref koi.WanderTarget, koi.BodyLen * 0.5f * koiScale, koi.TailLen * koiScale, 0.38f * koiScale, isBig: true, out edgeNormal);
        if (EnforceRockCollision(ref koi.Pos, ref koi.Vel, koi.SmoothDir, koi.BodyLen * 0.5f * koiScale, 0.34f * koiScale, ref koi.WanderTarget, isBig: true))
            ClampPositionToTank(ref koi.Pos, ref koi.Vel, koi.SmoothDir, koi.BodyLen * 0.5f * koiScale, koi.TailLen * koiScale, 0.38f * koiScale);
        if (hitEdge && edgeNormal.X != 0f) LeaveSideGlass(koi, edgeNormal);
        if (hitEdge && edgeNormal.X == 0f && koi.State == KoiBehavior.Cruise && koi.EdgeCooldown <= 0f)
        {
            koi.EdgeCooldown = 2.2f;
            // Pick an inviting interior target away from the contacted border (and deeper in Z if front glass was hit)
            float aspectScale = Math.Clamp(EffectiveAspect / (16f / 9f), 0.75f, 1.35f);
            float tx = edgeNormal.X != 0f ? edgeNormal.X * (1.6f + RandFloat() * 3.4f) * aspectScale : (RandFloat() - 0.5f) * 8.4f * aspectScale;
            float ty = edgeNormal.Y != 0f ? edgeNormal.Y * (0.45f + RandFloat() * 1.45f) : (RandFloat() - 0.5f) * 3.8f;
            float tz = edgeNormal.Z < 0f ? (-1.95f + RandFloat() * 1.55f) : (edgeNormal.Z > 0f ? (0.15f + RandFloat() * 1.15f) : (-1.85f + RandFloat() * 3.1f));
            koi.WanderTarget = new Vector3(tx, ty, tz);
            koi.WanderTimer = 3.5f + RandFloat() * 2.5f;
            if (RandFloat() < 0.50f)
            {
                // Option A: Hover calmly near the edge for 1.0 - 1.9s before turning away
                koi.EdgePauseTimer = 1.0f + RandFloat() * 0.90f;
                koi.Vel *= 0.22f;
            }
            else
            {
                // Option B: Crisp tail-flick turnaround sweep with trailing bubbles
                koi.EdgeTurnBoostTimer = 0.55f;
                koi.SwimEffort = MathF.Max(koi.SwimEffort, 1.52f);
                koi.WagAmp = MathF.Max(koi.WagAmp, 0.23f);
                Vector3 turnDir = SafeNormalize(koi.WanderTarget - koi.Pos, edgeNormal);
                koi.Vel = turnDir * 1.15f;
                for (int b = 0; b < 3; b++)
                {
                    SpawnBubble(
                        koi.Pos.X - koi.SmoothDir.X * (0.65f * koiScale) + (RandFloat() - 0.5f) * 0.20f,
                        koi.Pos.Y + (RandFloat() - 0.5f) * 0.14f,
                        koi.Pos.Z - koi.SmoothDir.Z * (0.65f * koiScale) + (RandFloat() - 0.5f) * 0.20f,
                        0.016f + RandFloat() * 0.016f, 0.58f + RandFloat() * 0.30f, 1.6f);
                }
            }
        }
        if (koi.EscapeTimer > 0f) koi.Dir = koi.EscapeDirection;
        else if (feedingHeading.HasValue && (!hitEdge || (koiIndex == HungryFishIndex && breachApproachActive))) koi.Dir = feedingHeading.Value;
        else if (koi.Vel.LengthSquared() > 0.0025f) koi.Dir = Vector3.Normalize(koi.Vel);

        // Steer Yaw/Pitch with an angular-velocity cap so wall rebounds or reversals never snap/twitch through zero.
        float targetYaw = MathF.Atan2(-koi.Dir.Z, koi.Dir.X);
        float yawDiff = targetYaw - koi.Yaw;
        while (yawDiff > MathF.PI) yawDiff -= MathF.Tau;
        while (yawDiff < -MathF.PI) yawDiff += MathF.Tau;
        float maxYawStep = (koi.State == KoiBehavior.Flee ? 4.4f : 2.3f) * dt;
        float yawStep = Math.Clamp(yawDiff * MathF.Min(1f, dt * 4.5f), -maxYawStep, maxYawStep);
        float yaw = koi.Yaw + yawStep;
        while (yaw > MathF.PI) yaw -= MathF.Tau;
        while (yaw < -MathF.PI) yaw += MathF.Tau;

        float pitchLimit = koi.BreachRecoveryTimer > 0f ? (koi.CursorReturnTarget.HasValue ? 0.94f : 0.48f) : 0.28f;
        float targetPitch = MathF.Asin(Math.Clamp(koi.Dir.Y, -pitchLimit, pitchLimit));
        float maxPitchStep = (koi.State == KoiBehavior.Flee ? 1.8f : 0.95f) * dt;
        float pitchStep = Math.Clamp((targetPitch - koi.Pitch) * MathF.Min(1f, dt * 3.0f), -maxPitchStep, maxPitchStep);
        float pitch = koi.Pitch + pitchStep;
        float cosP = MathF.Cos(pitch);
        koi.SmoothDir = new Vector3(MathF.Cos(yaw) * cosP, MathF.Sin(pitch), -MathF.Sin(yaw) * cosP);

        float clampedYawRate = Math.Clamp(yawStep / MathF.Max(0.012f, dt), -2.6f, 2.6f);
        koi.YawRate += (clampedYawRate - koi.YawRate) * MathF.Min(1f, dt * 4.2f);
        koi.LastYaw = yaw;

        float targetRoll = Math.Clamp(-koi.YawRate * 0.055f, -0.15f, 0.15f);
        koi.Roll += (targetRoll - koi.Roll) * MathF.Min(1f, dt * 4.5f);
        koi.Yaw = yaw;
        koi.Pitch = pitch;
        // Turning changes the body's vertical extent. Recheck after the new pose,
        // not only before it, so a raised head cannot cross the water surface.
        ClampPositionToTank(ref koi.Pos, ref koi.Vel, koi.SmoothDir, koi.BodyLen * 0.5f * koiScale,
            koi.TailLen * koiScale, 0.38f * koiScale);

        if (koi.EscapeTimer > 0f || Vector3.DistanceSquared(koi.Pos, koi.OrbitAnchor) > 36f)
        {
            koi.OrbitAnchor = koi.Pos;
            koi.OrbitTurn = 0f;
        }
        else if (!breachApproachActive)
        {
            koi.OrbitTurn += yawStep;
            if (MathF.Abs(koi.OrbitTurn) > MathF.PI)
            {
                // Break a small-area orbit before another lap with a short opposite turn
                // and a feeding pause, rather than continuing the same circular turn.
                float escapeYaw = yaw - MathF.Sign(koi.OrbitTurn) * 2.0f;
                koi.EscapeDirection = SafeNormalize(new Vector3(MathF.Cos(escapeYaw),
                    -koi.Pos.Y * 0.2f, -MathF.Sin(escapeYaw)), Vector3.UnitX);
                koi.EscapeTimer = 2f;
                koi.FeedCooldown = 3f;
                koi.FeedTarget = null;
                koi.WanderTarget = new Vector3(0f, 0f, -0.8f);
                koi.WanderTimer = 3f;
                koi.OrbitAnchor = koi.Pos;
                koi.OrbitTurn = 0f;
            }
        }


        float curSpeed = koi.Vel.Length();
        float glideWave = 0.5f + 0.5f * MathF.Sin(t * 0.92f + MathF.Sin(t * 0.37f) * 1.4f);
        float targetEffort = koi.State == KoiBehavior.Flee ? 1.55f : (koi.State == KoiBehavior.Feed ? 1.22f : (0.42f + glideWave * 0.68f + MathF.Abs(koi.YawRate) * 0.22f));
        koi.SwimEffort += (targetEffort - koi.SwimEffort) * MathF.Min(1f, dt * 4.5f);

        float wagFreq = 3.2f + curSpeed * 3.1f + koi.SwimEffort * 2.2f + koi.FleeEnergy * 5.2f;
        koi.WagPhase += wagFreq * dt;

        float wagAmp = 0.115f + koi.SwimEffort * 0.065f + MathF.Min(0.085f, curSpeed * 0.016f);
        float targetBend = Math.Clamp(koi.YawRate * 0.24f, -0.95f, 0.95f);
        koi.BodyBend += (targetBend - koi.BodyBend) * MathF.Min(1f, dt * 5.5f);

        koi.WagAmp = wagAmp;

        // Gentle surface ripple when a koi glides close to the water surface
        koi.SurfaceRippleTimer = MathF.Max(0f, koi.SurfaceRippleTimer - dt);
        if (koi.Pos.Y > WaterY - 0.62f && curSpeed > 0.42f && koi.SurfaceRippleTimer <= 0f)
        {
            koi.SurfaceRippleTimer = 1.15f + RandFloat() * 0.75f;
            SpawnRipple(koi.Pos.X, koi.Pos.Z, 0.78f + koiScale * 0.28f, 0.34f);
        }
    }

    void CueSmallFishTurn(BigKoiState koi, Vector3 previousHeading)
    {
        SmallKoiState? first = null, second = null;
        float firstDistance = 9f, secondDistance = 9f;
        int count = Math.Min(activeSmallFishCount, smallFish.Count);
        for (int i = 0; i < count; i++)
        {
            var fish = smallFish[i];
            Vector3 offset = fish.Pos - koi.Pos;
            float distance = offset.LengthSquared();
            if (distance < 0.9f || Vector3.Dot(offset, previousHeading) > 0.35f) continue;
            if (distance < firstDistance)
            {
                second = first;
                secondDistance = firstDistance;
                first = fish;
                firstDistance = distance;
            }
            else if (distance < secondDistance)
            {
                second = fish;
                secondDistance = distance;
            }
        }
        if (first == null) return;
        imitationCooldown = 3.5f + RandFloat() * 1.5f;
        first.ImitationDelay = 0.28f;
        first.ImitationTime = 0.70f;
        if (second == null) return;
        second.ImitationDelay = RandFloat() < 0.4f ? 0.68f : 0.46f;
        second.ImitationTime = 0.58f;
    }

    void UpdateSmallFish(float dt, float t)
    {
        int effSmall = bigKois.Count >= 2 ? 0 : activeSmallFishCount;
        int count = Math.Min(effSmall, smallFish.Count);
        for (int i = 0; i < count; i++)
        {
            var f = smallFish[i];
            FoodPellet? nearestFood = FindNearestSmallFishFood(f.Pos, out float foodDist);

            Vector3 sep = Vector3.Zero, ali = Vector3.Zero, coh = Vector3.Zero;
            int neighbors = 0;
            for (int j = 0; j < count; j++)
            {
                if (i == j) continue;
                var o = smallFish[j];
                Vector3 diff = f.Pos - o.Pos;
                float distSq = diff.LengthSquared();
                if (distSq < 2.2f && distSq > 0.0001f)
                {
                    float d = MathF.Sqrt(distSq);
                    neighbors++;
                    ali += o.Vel;
                    coh += o.Pos;
                    if (d < 0.58f) sep += diff * ((0.58f - d) / d);
                }
            }

            Vector3 accel = Vector3.Zero;
            if (neighbors > 0)
            {
                ali = SafeNormalize(ali / neighbors, f.Dir) * (nearestFood != null ? 0.38f : 0.80f);
                coh = (coh / neighbors - f.Pos) * (nearestFood != null ? 0.16f : 0.40f);
                accel += ali + coh + sep * 2.6f;
            }

            float distBig = float.PositiveInfinity;
            float avoidR = 1.15f;
            bool anyBigFlee = false;
            for (int bi = 0; bi < bigKois.Count; bi++)
            {
                if (bi == HungryFishIndex && hungryFishAway) continue;
                var bk = bigKois[bi];
                Vector3 fromBig = f.Pos - bk.Pos;
                float dB = fromBig.Length();
                float rB = bk.State == KoiBehavior.Flee ? 2.2f : (bk.State == KoiBehavior.Feed ? 1.55f : 1.15f);
                if (dB < distBig) { distBig = dB; avoidR = rB; }
                if (dB < rB && dB > 0.01f)
                {
                    if (bk.State == KoiBehavior.Flee) anyBigFlee = true;
                    float push = (1f - dB / rB) * (bk.State == KoiBehavior.Flee ? 8.5f : (bk.State == KoiBehavior.Feed ? 5.2f : 3.2f));
                    accel += SafeNormalize(fromBig, Vector3.UnitX) * push;
                }
            }

            if (nearestFood != null)
            {
                Vector3 toFood = nearestFood.Pos - f.Pos;
                float yieldFactor = distBig < avoidR
                    ? Math.Clamp((distBig - 0.55f) / MathF.Max(0.2f, avoidR - 0.55f), 0.12f, 1f)
                    : 1f;
                if (toFood.LengthSquared() > 0.0001f) accel += Vector3.Normalize(toFood) * (4.8f * yieldFactor);
                if (foodDist < 0.30f) ConsumePellet(nearestFood, f.Pos, isBig: false);
            }
            else
            {
                accel.X += MathF.Sin(t * 0.9f + i * 2.1f) * 0.48f + windBias * 0.15f;
                accel.Y += MathF.Cos(t * 0.8f + i * 1.7f) * 0.20f;
                accel.Z += MathF.Sin(t * 0.7f + i * 3.3f) * 0.38f;
                float followWave = MathF.Sin(t * 0.28f + i * 0.4f);
                if (i < 3 && bigKois.Count == 1 && !hungryFishAway && bigKois[0].State == KoiBehavior.Cruise
                    && distBig > avoidR + 0.35f && f.ImitationTime <= 0f && followWave > 0.35f)
                {
                    var leader = bigKois[0];
                    Vector3 right = SafeNormalize(new Vector3(-leader.SmoothDir.Z, 0f, leader.SmoothDir.X), Vector3.UnitZ);
                    Vector3 followSlot = leader.Pos - leader.SmoothDir * (1.65f + i * 0.55f)
                        + right * ((i - 1) * 0.45f) + new Vector3(0f, -0.08f * i, 0f);
                    followSlot = new Vector3(
                        Math.Clamp(followSlot.X, -SwimHalfW + 0.75f, SwimHalfW - 0.75f),
                        Math.Clamp(followSlot.Y, SwimMinY + 0.38f, SwimMaxY - 0.38f),
                        Math.Clamp(followSlot.Z, -SwimHalfD + 0.65f, SwimHalfD - 0.65f));
                    Vector3 toSlot = followSlot - f.Pos;
                    float slotDist = toSlot.Length();
                    if (slotDist > 0.38f && slotDist < 4.5f)
                    {
                        float ramp = Math.Clamp((followWave - 0.35f) / 0.25f, 0f, 1f);
                        accel += (toSlot / slotDist) * (1.10f * ramp);
                    }
                }
            }

            if (nearestFood != null || hungryFishAway || bigKois.Count != 1 || bigKois[0].State != KoiBehavior.Cruise)
                f.ImitationDelay = f.ImitationTime = 0f;
            if (f.ImitationDelay > 0f)
            {
                f.ImitationDelay -= dt;
                if (f.ImitationDelay <= 0f) f.ImitationHeading = bigKois[0].SmoothDir;
            }
            else if (f.ImitationTime > 0f)
            {
                f.ImitationTime -= dt;
                accel += (f.ImitationHeading * f.MaxSpeed - f.Vel) * 1.85f;
            }

            accel += ComputeSoftWallSteer(f.Pos, 0.45f, 0.28f, 0.55f, 3.8f);
            accel += ComputeRockAvoidSteer(f.Pos, f.Vel, 0.12f * f.Scale, 0.10f * f.Scale, 0.12f * f.Scale, 2.65f);
            f.Vel += accel * (dt * 1.65f);
            float spd = f.Vel.Length();
            float maxSpd = nearestFood != null ? f.MaxSpeed * 1.45f : (anyBigFlee && distBig < avoidR ? f.MaxSpeed * 1.65f : f.MaxSpeed);
            if (spd > maxSpd) f.Vel *= maxSpd / spd;
            else if (spd < 0.48f && spd > 0.001f) f.Vel *= 0.48f / spd;

            f.Pos += f.Vel * dt;
            if (spd > 0.02f) f.Dir = Vector3.Normalize(f.Vel);
            Vector3 dummy1 = Vector3.Zero, dummy2 = Vector3.Zero;
            EnforceTankRebound(ref f.Pos, ref f.Vel, f.Dir, ref dummy1, ref dummy2, 0.24f, 0.22f, 0.14f, isBig: false);
            if (EnforceRockCollision(ref f.Pos, ref f.Vel, f.Dir, 0.24f * f.Scale, 0.15f * f.Scale, ref dummy2, isBig: false))
                ClampPositionToTank(ref f.Pos, ref f.Vel, f.Dir, 0.24f * f.Scale, 0.22f * f.Scale, 0.14f * f.Scale);

            float curSpd = f.Vel.Length();
            if (curSpd > 0.04f)
            {
                Vector3 nextDir = SafeNormalize(f.Vel, f.Dir);
                // Avoid zero-vector singularity on 180-degree reversals by nudging sideways slightly.
                if (Vector3.Dot(f.SmoothDir, nextDir) < -0.92f)
                    nextDir = SafeNormalize(nextDir + new Vector3(-f.SmoothDir.Z, 0f, f.SmoothDir.X) * 0.35f, nextDir);
                f.SmoothDir = SafeNormalize(Vector3.Lerp(f.SmoothDir, nextDir, MathF.Min(1f, dt * 4.8f)), f.Dir);
            }
            ClampPositionToTank(ref f.Pos, ref f.Vel, f.SmoothDir,
                0.24f * f.Scale, 0.22f * f.Scale, 0.14f * f.Scale);
            f.WagPhase += (7.2f + curSpd * 4.5f) * dt;
        }
    }

    void UpdateEnvironment(float dt, float t)
    {
        oxygenTimer -= dt;
        const float interval = 0.072f;
        while (oxygenTimer <= 0f)
        {
            oxygenTimer += interval * (0.7f + RandFloat() * 0.6f);
            float ang = RandFloat() * MathF.Tau;
            float rad = MathF.Sqrt(RandFloat()) * 0.20f;
            bool isFine = RandFloat() < 0.68f;
            float r = isFine ? (0.015f + RandFloat() * 0.015f) : (0.028f + RandFloat() * 0.024f);
            SpawnBubble(
                oxygenPos.X + MathF.Cos(ang) * rad,
                oxygenPos.Y + 0.085f,
                oxygenPos.Z + MathF.Sin(ang) * rad,
                r, 0.75f + r * 20f + RandFloat() * 0.35f, 5.5f);
        }

        oxygenRippleTimer -= dt;
        if (oxygenRippleTimer <= 0f)
        {
            oxygenRippleTimer = 0.55f;
            SpawnRipple(oxygenPos.X + (RandFloat() - 0.5f) * 0.42f, oxygenPos.Z + (RandFloat() - 0.5f) * 0.42f, 0.68f + RandFloat() * 0.32f, 0.42f);
        }

        for (int i = pendingRipples.Count - 1; i >= 0; i--)
        {
            var pr = pendingRipples[i];
            pr.Delay -= dt;
            if (pr.Delay <= 0f)
            {
                SpawnRipple(pr.X, pr.Z, pr.MaxScale, pr.Opacity);
                pendingRipples.RemoveAt(i);
            }
            else pendingRipples[i] = pr;
        }

        if (birthCeremonyActive)
        {
            birthCeremonyAge += dt;
            if (!birthCeremonyRevealed)
            {
                // Phase 1 (0..1.45s): suspenseful underwater stardust vortex swirl + rising ripples & bubbles
                birthCeremonyPulseTimer -= dt;
                if (birthCeremonyPulseTimer <= 0f)
                {
                    birthCeremonyPulseTimer = 0.24f;
                    SpawnRipple((RandFloat() - 0.5f) * 0.7f, (RandFloat() - 0.5f) * 0.45f, 1.85f + birthCeremonyAge * 0.55f, 0.72f);
                    for (int b = 0; b < 3; b++)
                        SpawnBubble((RandFloat() - 0.5f) * 0.85f, -0.35f + RandFloat() * 0.5f, (RandFloat() - 0.5f) * 0.65f, 0.022f + RandFloat() * 0.022f, 0.95f + RandFloat() * 0.45f, 2.0f);
                }
                birthCeremonyVortexTimer -= dt;
                if (birthCeremonyVortexTimer <= 0f)
                {
                    birthCeremonyVortexTimer = 0.11f;
                    float prog = Math.Clamp(birthCeremonyAge / 1.45f, 0f, 1f);
                    float ringR = 1.35f - prog * 0.85f;
                    byte vTint = (birthCeremonyOutcome is PrivacyStore.Koi3DBirthOutcome.RareMutation or PrivacyStore.Koi3DBirthOutcome.FullPondTransmute && birthCeremonyHighlightVariant == 4)
                        ? (byte)1
                        : (byte)0;
                    for (int k = 0; k < 2; k++)
                    {
                        float a = birthCeremonyAge * 5.2f + k * MathF.PI;
                        Vector3 pos = new(MathF.Cos(a) * ringR, -0.15f + prog * 0.35f + (RandFloat() - 0.5f) * 0.15f, MathF.Sin(a) * ringR * 0.65f);
                        Vector3 tangent = new(-MathF.Sin(a) * 1.15f - MathF.Cos(a) * 0.55f, 0.28f, MathF.Cos(a) * 0.75f - MathF.Sin(a) * 0.38f);
                        SpawnStardustWithVel(pos, tangent, 0.015f + prog * 0.008f, 0.62f, vTint);
                    }
                }
                for (int i = 0; i < bigKois.Count; i++)
                {
                    var k = bigKois[i];
                    float ang = simTime * 2.4f + i * (MathF.Tau / Math.Max(1, bigKois.Count));
                    k.WanderTarget = new Vector3(MathF.Cos(ang) * 1.15f, 0.05f + MathF.Sin(ang * 1.5f) * 0.28f, MathF.Sin(ang) * 0.65f);
                    k.WanderTimer = 0.2f;
                    k.SwimEffort = MathF.Max(k.SwimEffort, 1.55f);
                }
                if (birthCeremonyAge >= 1.45f)
                {
                    birthCeremonyRevealed = true;
                    if (birthCeremonyNextFish != null)
                    {
                        ApplyColony(birthCeremonyNextFish, dramaticNewborn: true);
                        familiarity = birthCeremonyNextFam;
                        birthCeremonyNextFish = null;
                    }
                    // Phase 2 (1.45s): dramatic reveal tailored to outcome!
                    if (birthCeremonyOutcome is PrivacyStore.Koi3DBirthOutcome.RareMutation or PrivacyStore.Koi3DBirthOutcome.FullPondTransmute)
                    {
                        byte tint = birthCeremonyHighlightVariant == 4 ? (byte)1 : (byte)0;
                        for (int r = 0; r < 4; r++)
                            SpawnRipple((RandFloat() - 0.5f) * 1.4f, (RandFloat() - 0.5f) * 0.8f, 2.5f + r * 0.55f, 0.88f);
                        for (int b = 0; b < 18; b++)
                            SpawnBubble((RandFloat() - 0.5f) * 1.4f, -0.1f + RandFloat() * 0.6f, (RandFloat() - 0.5f) * 0.9f, 0.026f + RandFloat() * 0.028f, 1.0f + RandFloat() * 0.6f, 2.4f);
                        // 360-degree expanding stardust ring
                        for (int s = 0; s < 20; s++)
                        {
                            float ang = s * (MathF.Tau / 20f);
                            Vector3 dir = new(MathF.Cos(ang) * 1.85f, (RandFloat() - 0.35f) * 0.55f, MathF.Sin(ang) * 1.15f);
                            SpawnStardustWithVel(new Vector3(0f, 0.05f, 0f), dir, 0.021f + RandFloat() * 0.011f, 1.05f, tint);
                        }
                        for (int s = 0; s < 12; s++)
                            SpawnStardust((RandFloat() - 0.5f) * 2.1f, (RandFloat() - 0.5f) * 0.9f, (RandFloat() - 0.5f) * 1.3f, 0.018f + RandFloat() * 0.012f, tint);
                        for (int i = 0; i < bigKois.Count; i++) bigKois[i].SwimEffort = 1.80f;
                    }
                    else if (birthCeremonyOutcome == PrivacyStore.Koi3DBirthOutcome.Dystocia)
                    {
                        // Soft silver-white mist dispersion + somber ripple when dystocia occurs
                        SpawnRipple(0f, 0f, 2.2f, 0.65f);
                        for (int b = 0; b < 6; b++)
                            SpawnBubble((RandFloat() - 0.5f) * 0.9f, 0f, (RandFloat() - 0.5f) * 0.7f, 0.020f, 0.65f, 1.8f);
                        for (int s = 0; s < 14; s++)
                        {
                            float ang = s * (MathF.Tau / 14f);
                            Vector3 dir = new(MathF.Cos(ang) * 0.72f, 0.14f + RandFloat() * 0.18f, MathF.Sin(ang) * 0.48f);
                            SpawnStardustWithVel(new Vector3(0f, 0.05f, 0f), dir, 0.017f + RandFloat() * 0.008f, 1.10f, tintMode: 2);
                        }
                        for (int i = 0; i < bigKois.Count; i++) bigKois[i].SwimEffort = 0.85f;
                    }
                    else
                    {
                        // Joyful normal birth or full-pond coin burst: 360-degree golden ring + bubbles
                        for (int r = 0; r < 3; r++)
                            SpawnRipple((RandFloat() - 0.5f) * 1.3f, (RandFloat() - 0.5f) * 0.7f, 2.3f + r * 0.45f, 0.82f);
                        for (int b = 0; b < 16; b++)
                            SpawnBubble((RandFloat() - 0.5f) * 1.3f, -0.1f + RandFloat() * 0.5f, (RandFloat() - 0.5f) * 0.9f, 0.024f + RandFloat() * 0.026f, 0.9f + RandFloat() * 0.5f, 2.3f);
                        int ringCount = birthCeremonyOutcome == PrivacyStore.Koi3DBirthOutcome.FullPondCoins ? 18 : 14;
                        for (int s = 0; s < ringCount; s++)
                        {
                            float ang = s * (MathF.Tau / ringCount);
                            Vector3 dir = new(MathF.Cos(ang) * 1.45f, (RandFloat() - 0.3f) * 0.42f, MathF.Sin(ang) * 0.95f);
                            SpawnStardustWithVel(new Vector3(0f, 0.05f, 0f), dir, 0.017f + RandFloat() * 0.009f, 0.88f, tintMode: 0);
                        }
                        for (int i = 0; i < bigKois.Count; i++) bigKois[i].SwimEffort = 1.65f;
                    }
                }
            }
            else if (birthCeremonyAge >= 2.55f)
            {
                birthCeremonyActive = false;
            }
        }

        for (int i = stardusts.Count - 1; i >= 0; i--)
        {
            var sd = stardusts[i];
            sd.Age += dt;
            sd.Pos += sd.Vel * dt;
            sd.Vel *= 0.96f;
            if (sd.Age >= sd.Life) stardusts.RemoveAt(i);
            else stardusts[i] = sd;
        }

        for (int i = splashDrops.Count - 1; i >= 0; i--)
        {
            var d = splashDrops[i];
            d.Age += dt;
            d.Vel.Y -= 7.8f * dt;
            d.Pos += d.Vel * dt;
            if (d.Pos.Y <= WaterY || d.Age > 0.45f) splashDrops.RemoveAt(i);
            else splashDrops[i] = d;
        }

        for (int i = bubbles.Count - 1; i >= 0; i--)
        {
            var b = bubbles[i];
            b.Age += dt;
            b.Pos.Y += b.Vy * dt;
            b.Pos.X += (b.Vx + MathF.Sin(t * b.WobbleFreq + b.WobblePhase) * b.WobbleAmp + windBias * 0.18f) * dt;
            b.Pos.Z += (b.Vz + MathF.Cos(t * (b.WobbleFreq * 0.88f) + b.WobblePhase) * b.WobbleAmp) * dt;
            b.Vx *= 0.96f; b.Vz *= 0.96f;
            if (b.Pos.Y >= WaterY - 0.03f || b.Age >= b.Life) bubbles.RemoveAt(i);
            else bubbles[i] = b;
        }

        for (int i = ripples.Count - 1; i >= 0; i--)
        {
            var rp = ripples[i];
            rp.Age += dt;
            if (rp.Age >= rp.MaxAge) ripples.RemoveAt(i);
            else ripples[i] = rp;
        }

        float plantXScale = Math.Clamp(EffectiveAspect / (16f / 9f), 0.76f, 1.34f);
        for (int p = 0; p < plants.Count; p++)
        {
            var blade = plants[p];
            float wakePush = 0f;
            Vector3 rootPos = new(blade.World.M41 * plantXScale, blade.World.M42 + blade.Height * 0.45f, blade.World.M43);
            for (int ki = 0; ki < bigKois.Count; ki++)
            {
                if (ki == HungryFishIndex && hungryFishAway) continue;
                var k = bigKois[ki];
                float d2 = Vector3.DistanceSquared(k.Pos, rootPos);
                if (d2 < 3.4f)
                {
                    float influence = (1f - MathF.Sqrt(d2) / 1.85f);
                    wakePush += Math.Clamp(k.Vel.X * 0.22f, -0.34f, 0.34f) * influence;
                }
            }
            blade.WakeBend += (Math.Clamp(wakePush, -0.38f, 0.38f) - blade.WakeBend) * MathF.Min(1f, dt * 4.5f);
            var pos = blade.Mesh.Positions;
            var orig = blade.OrigPositions;
            var uvs = blade.Mesh.Uvs;
            float wakeFactor = blade.IsBroadLeaf ? 0.45f : 1.0f;
            for (int i = 0; i < pos.Length; i++)
            {
                float frac = Math.Clamp(1f - uvs[i].Y, 0f, 1f);
                float f2 = frac * frac;
                float bend = MathF.Sin(t * 1.08f + blade.Phase - frac * 2.4f) * blade.SwayAmp * f2
                           + MathF.Sin(t * 1.92f + blade.Phase * 1.35f - frac * 3.8f) * blade.SwayAmp * 0.24f * frac
                           + (windBias * 0.16f + blade.WakeBend * wakeFactor) * f2;
                float droopY = -MathF.Abs(bend) * 0.14f * frac;
                pos[i] = new Vector3(orig[i].X + bend, orig[i].Y + droopY, orig[i].Z + bend * 0.34f);
            }
        }
    }

    void SpawnStardust(float x, float y, float z, float radius, byte tintMode)
    {
        if (stardusts.Count > 72) return;
        stardusts.Add(new StardustParticle
        {
            Pos = new Vector3(x, y, z),
            Vel = new Vector3((RandFloat() - 0.5f) * 0.22f, 0.14f + RandFloat() * 0.14f, (RandFloat() - 0.5f) * 0.22f),
            Radius = radius,
            Phase = RandFloat() * MathF.Tau,
            Life = (tintMode == 1 ? 0.95f : 0.78f) + RandFloat() * 0.35f,
            TintMode = tintMode
        });
    }

    void SpawnStardustWithVel(Vector3 pos, Vector3 vel, float radius, float life, byte tintMode)
    {
        if (stardusts.Count > 88) return;
        stardusts.Add(new StardustParticle
        {
            Pos = pos,
            Vel = vel,
            Radius = radius,
            Phase = RandFloat() * MathF.Tau,
            Life = life,
            TintMode = tintMode
        });
    }

    void SpawnBubble(float x, float y, float z, float radius, float vy, float life)
    {
        if (bubbles.Count > 75) return;
        bubbles.Add(new BubbleState
        {
            Pos = new Vector3(x, y, z),
            Radius = radius,
            Vy = vy,
            Vx = (RandFloat() - 0.5f) * 0.22f,
            Vz = (RandFloat() - 0.5f) * 0.22f,
            WobblePhase = RandFloat() * MathF.Tau,
            WobbleFreq = 3.4f + RandFloat() * 3.2f,
            WobbleAmp = 0.14f + radius * 3.5f,
            Life = life
        });
    }

    void SpawnRipple(float x, float z, float maxScale, float opacity)
    {
        if (ripples.Count > 18) return;
        ripples.Add(new SurfaceRipple { X = x, Z = z, Age = 0f, MaxAge = 1.35f, MaxScale = maxScale, BaseOpacity = opacity });
    }

    void SpawnSplash(float x, float z, int count)
    {
        if (splashDrops.Count > 18) return;
        for (int i = 0; i < count; i++)
        {
            float ang = RandFloat() * MathF.Tau;
            float spd = 0.28f + RandFloat() * 0.42f;
            splashDrops.Add(new SplashDrop
            {
                Pos = new Vector3(x + (RandFloat() - 0.5f) * 0.06f, WaterY + 0.02f, z + (RandFloat() - 0.5f) * 0.06f),
                Vel = new Vector3(MathF.Cos(ang) * spd, 0.95f + RandFloat() * 0.65f, MathF.Sin(ang) * spd)
            });
        }
    }

    void GetSafeTankBounds(float z, Vector3 dir, float halfBody, float tailExtra, float sideRadius,
        out float maxX, out float minY, out float maxY, out float minZ, out float maxZ)
    {
        // Exact perspective frustum half-extents at depth z (fovY = 32 deg -> tan(16 deg) = 0.28675)
        float camDist = MathF.Max(5.2f, baseCamPos.Z - z);
        float visHalfH = camDist * 0.28675f;
        float visHalfW = visHalfH * EffectiveAspect;
        float screenCenterY = -0.06f + (z / baseCamPos.Z) * (baseCamPos.Y + 0.06f);

        // Tight nose/fin clearance so koi explore the full visible widget area without clipping out
        float bodyRadius = halfBody + tailExtra * 0.38f;
        float padX = MathF.Max(sideRadius * 0.85f, MathF.Abs(dir.X) * bodyRadius + sideRadius * 0.22f) + 0.08f;
        float padY = MathF.Max(sideRadius * 0.80f, MathF.Abs(dir.Y) * bodyRadius + sideRadius * 0.18f) + 0.06f;
        float padZ = MathF.Max(sideRadius * 1.05f, MathF.Abs(dir.Z) * (halfBody + tailExtra * 0.35f)) + 0.14f;

        maxX = MathF.Max(1.0f, MathF.Min(SwimHalfW, visHalfW - 0.10f) - padX);
        maxY = MathF.Min(SwimMaxY - padY * 0.25f, screenCenterY + visHalfH - 0.12f - padY);
        // The camera's visible area extends above the water. Visibility is not a
        // swimming boundary: keep the body, including pose/breathing clearance, submerged.
        float surfacePad = MathF.Max(padY, sideRadius * 1.12f + MathF.Abs(dir.Y) * halfBody * 0.25f) + 0.025f;
        maxY = MathF.Min(maxY, WaterY - surfacePad);
        minY = MathF.Max(SwimMinY + padY * 0.25f, screenCenterY - visHalfH + 0.12f + padY);
        if (minY > maxY) minY = maxY;

        minZ = MathF.Min(-0.50f, -SwimHalfD + padZ * 0.65f);
        maxZ = MathF.Max(0.55f, 2.05f - padZ * 0.72f);
    }

    Vector3 PickRandomTankPoint(float marginX, float marginY, float marginZ)
    {
        Vector3 candidate = Vector3.Zero;
        for (int attempt = 0; attempt < 8; attempt++)
        {
            float z = -SwimHalfD + marginZ + RandFloat() * MathF.Max(1.0f, (2.05f + SwimHalfD) - marginZ * 2f);
            float camDist = MathF.Max(5.2f, baseCamPos.Z - z);
            float visHalfH = camDist * 0.28675f;
            float visHalfW = visHalfH * EffectiveAspect;
            float screenCenterY = -0.06f + (z / baseCamPos.Z) * (baseCamPos.Y + 0.06f);

            float usableHalfW = MathF.Max(1.4f, MathF.Min(SwimHalfW, visHalfW - 0.16f) - marginX);
            float topY = MathF.Min(SwimMaxY - marginY, screenCenterY + visHalfH - 0.18f - marginY);
            topY = MathF.Min(topY, WaterY - marginY - 0.08f);
            float botY = MathF.Max(SwimMinY + marginY, screenCenterY - visHalfH + 0.18f + marginY);
            if (botY > topY) botY = topY = screenCenterY;

            candidate = new Vector3(
                (RandFloat() - 0.5f) * usableHalfW * 2f,
                botY + RandFloat() * (topY - botY),
                z);
            if (!IsInsideAnyRock(candidate, 0.28f, 0.22f, 0.26f))
                return candidate;
        }
        return candidate;
    }

    float GetSceneryXScale() => Math.Clamp(EffectiveAspect / (16f / 9f), 0.76f, 1.34f);

    bool IsInsideAnyRock(Vector3 pos, float padX, float padY, float padZ)
    {
        float xScale = GetSceneryXScale();
        for (int i = 0; i < rockColliders.Count; i++)
        {
            var r = rockColliders[i];
            float dx = (pos.X - r.BaseX * xScale) / (r.Rx + padX);
            float dy = (pos.Y - r.Y) / (r.Ry + padY);
            float dz = (pos.Z - r.Z) / (r.Rz + padZ);
            if (dx * dx + dy * dy + dz * dz < 1.0f)
                return true;
        }
        return false;
    }

    Vector3 ComputeRockAvoidSteer(Vector3 pos, Vector3 vel, float padX, float padY, float padZ, float strength)
    {
        if (rockColliders.Count == 0) return Vector3.Zero;
        float xScale = GetSceneryXScale();
        Vector3 steer = Vector3.Zero;
        for (int i = 0; i < rockColliders.Count; i++)
        {
            var r = rockColliders[i];
            float cx = r.BaseX * xScale;
            float sx = r.Rx + padX + 0.30f;
            float sy = r.Ry + padY + 0.24f;
            float sz = r.Rz + padZ + 0.28f;
            float dx = pos.X - cx;
            float dy = pos.Y - r.Y;
            float dz = pos.Z - r.Z;
            float nx = dx / sx, ny = dy / sy, nz = dz / sz;
            float u2 = nx * nx + ny * ny + nz * nz;
            if (u2 >= 1.0f || u2 < 1e-6f) continue;

            float u = MathF.Sqrt(u2);
            float weight = (1f - u) * (1f - u) * strength;
            Vector3 normal = SafeNormalize(new Vector3(dx / (sx * sx), dy / (sy * sy), dz / (sz * sz)), Vector3.UnitY);
            if (normal.Y < 0.15f && pos.Y < FloorY + 0.95f)
                normal = SafeNormalize(new Vector3(normal.X, MathF.Max(0.45f, normal.Y + 0.55f), normal.Z), Vector3.UnitY);

            Vector3 tangent = vel - normal * Vector3.Dot(vel, normal);
            if (tangent.LengthSquared() < 0.06f)
            {
                float preferZ = dz <= 0f ? -1f : 1f;
                float inwardX = cx > 0f ? -0.55f : 0.55f;
                tangent = new Vector3(inwardX, 0.65f, preferZ * 0.80f);
            }
            tangent = SafeNormalize(tangent, Vector3.UnitY);
            steer += (normal * 1.05f + tangent * 0.75f) * weight;
        }
        return steer;
    }

    bool EnforceRockCollision(ref Vector3 pos, ref Vector3 vel, Vector3 dir, float halfBody, float sideRadius, ref Vector3 wanderTarget, bool isBig)
    {
        if (rockColliders.Count == 0) return false;
        float xScale = GetSceneryXScale();
        float bodyPadX = MathF.Max(sideRadius, MathF.Abs(dir.X) * halfBody * 0.78f + sideRadius * 0.25f) + 0.05f;
        float bodyPadY = MathF.Max(sideRadius, MathF.Abs(dir.Y) * halfBody * 0.68f + sideRadius * 0.24f) + 0.05f;
        float bodyPadZ = MathF.Max(sideRadius, MathF.Abs(dir.Z) * halfBody * 0.84f + sideRadius * 0.28f) + 0.07f;

        Vector3 totalPush = Vector3.Zero;
        Vector3 avgNormal = Vector3.Zero;
        int hitCount = 0;
        float highestEscapeY = pos.Y;
        float escapeBiasX = 0f;

        for (int i = 0; i < rockColliders.Count; i++)
        {
            var r = rockColliders[i];
            float cx = r.BaseX * xScale;
            float rx = r.Rx + bodyPadX;
            float ry = r.Ry + bodyPadY;
            float rz = r.Rz + bodyPadZ;

            float dx = pos.X - cx;
            float dy = pos.Y - r.Y;
            float dz = pos.Z - r.Z;
            float nx = dx / rx, ny = dy / ry, nz = dz / rz;
            float u2 = nx * nx + ny * ny + nz * nz;
            if (u2 >= 1.0f) continue;

            float u = MathF.Sqrt(MathF.Max(0.08f, u2));
            Vector3 grad = new Vector3(dx / (rx * rx), dy / (ry * ry), dz / (rz * rz));
            Vector3 normal = grad.LengthSquared() > 1e-6f ? Vector3.Normalize(grad) : Vector3.UnitY;

            if (pos.Y < FloorY + sideRadius + 0.45f && normal.Y < 0.30f)
                normal = SafeNormalize(new Vector3(normal.X * 0.65f, 0.75f, normal.Z), Vector3.UnitY);

            float pen = MathF.Min(0.18f, (1.0f - u) * MathF.Min(rx, MathF.Min(ry, rz)));
            totalPush += normal * (pen + 0.004f);
            avgNormal += normal;
            hitCount++;
            highestEscapeY = MathF.Max(highestEscapeY, r.Y + ry + 0.35f);
            escapeBiasX += cx > 0f ? -0.6f : 0.6f;
        }

        if (hitCount == 0) return false;

        Vector3 netNormal = SafeNormalize(avgNormal, Vector3.UnitY);
        const float maxPushPerFrame = 0.085f;
        float pushLen = totalPush.Length();
        if (pushLen > maxPushPerFrame)
            totalPush *= maxPushPerFrame / pushLen;
        if (pos.Y + totalPush.Y < FloorY + sideRadius + 0.10f && totalPush.Y < 0f)
            totalPush.Y = MathF.Max(0f, (FloorY + sideRadius + 0.10f) - pos.Y);

        pos += totalPush;
        float vn = Vector3.Dot(vel, netNormal);
        if (vn < 0f) vel -= netNormal * vn;

        if (isBig && IsInsideAnyRock(wanderTarget, 0.28f, 0.22f, 0.28f))
        {
            wanderTarget.Y = MathF.Max(wanderTarget.Y, highestEscapeY);
            wanderTarget.X += escapeBiasX / hitCount;
        }
        return true;
    }

    void ClampPositionToTank(ref Vector3 pos, ref Vector3 vel, Vector3 dir, float halfBody, float tailExtra, float sideRadius)
    {
        GetSafeTankBounds(pos.Z, dir, halfBody, tailExtra, sideRadius, out float maxX, out float minY, out float maxY, out float minZ, out float maxZ);
        if (pos.X > maxX) { pos.X = maxX; if (vel.X > 0f) vel.X = 0f; }
        else if (pos.X < -maxX) { pos.X = -maxX; if (vel.X < 0f) vel.X = 0f; }
        if (pos.Y > maxY) { pos.Y = maxY; if (vel.Y > 0f) vel.Y = 0f; }
        else if (pos.Y < minY) { pos.Y = minY; if (vel.Y < 0f) vel.Y = 0f; }
        if (pos.Z > maxZ) { pos.Z = maxZ; if (vel.Z > 0f) vel.Z = 0f; }
        else if (pos.Z < minZ) { pos.Z = minZ; if (vel.Z < 0f) vel.Z = 0f; }
    }

    Vector3 ComputeSoftWallSteer(Vector3 pos, float marginX, float marginY, float marginZ, float strength)
    {
        Vector3 s = Vector3.Zero;
        float camDist = MathF.Max(5.2f, baseCamPos.Z - pos.Z);
        float visHalfH = camDist * 0.28675f;
        float visHalfW = visHalfH * EffectiveAspect;
        float screenCenterY = -0.06f + (pos.Z / baseCamPos.Z) * (baseCamPos.Y + 0.06f);

        float maxX = MathF.Max(1.2f, MathF.Min(SwimHalfW, visHalfW - 0.16f) - marginX);
        float maxY = MathF.Min(SwimMaxY - marginY, screenCenterY + visHalfH - 0.16f - marginY);
        float minY = MathF.Max(SwimMinY + marginY, screenCenterY - visHalfH + 0.16f + marginY);
        float minZ = -SwimHalfD + marginZ;
        float maxZ = 2.05f - marginZ;

        if (pos.X > maxX) s.X -= ((pos.X - maxX) / marginX) * strength;
        if (pos.X < -maxX) s.X += ((-maxX - pos.X) / marginX) * strength;
        if (pos.Y > maxY) s.Y -= ((pos.Y - maxY) / marginY) * strength;
        if (pos.Y < minY) s.Y += ((minY - pos.Y) / marginY) * strength;
        if (pos.Z > maxZ) s.Z -= ((pos.Z - maxZ) / marginZ) * (strength * 1.45f);
        if (pos.Z < minZ) s.Z += ((minZ - pos.Z) / marginZ) * strength;
        return s;
    }

    bool EnforceTankRebound(ref Vector3 pos, ref Vector3 vel, Vector3 dir, ref Vector3 fleeTarget, ref Vector3 wanderTarget, float halfBody, float tailExtra, float sideRadius, bool isBig)
        => EnforceTankRebound(ref pos, ref vel, dir, ref fleeTarget, ref wanderTarget, halfBody, tailExtra, sideRadius, isBig, out _);

    bool EnforceTankRebound(ref Vector3 pos, ref Vector3 vel, Vector3 dir, ref Vector3 fleeTarget, ref Vector3 wanderTarget, float halfBody, float tailExtra, float sideRadius, bool isBig, out Vector3 edgeNormal)
    {
        GetSafeTankBounds(pos.Z, dir, halfBody, tailExtra, sideRadius, out float maxX, out float minY, out float maxY, out float minZ, out float maxZ);
        float boost = isBig ? 0.78f : 0.80f;
        float minReb = isBig ? 0.55f : 0.40f;
        bool hit = false;
        edgeNormal = Vector3.Zero;

        if (pos.X > maxX) { pos.X = maxX; vel.X = -MathF.Max(minReb, MathF.Abs(vel.X) * boost); hit = true; edgeNormal.X = -1f; if (isBig) { fleeTarget.X = -MathF.Abs(fleeTarget.X); wanderTarget.X = -MathF.Abs(wanderTarget.X); } }
        else if (pos.X < -maxX) { pos.X = -maxX; vel.X = MathF.Max(minReb, MathF.Abs(vel.X) * boost); hit = true; edgeNormal.X = 1f; if (isBig) { fleeTarget.X = MathF.Abs(fleeTarget.X); wanderTarget.X = MathF.Abs(wanderTarget.X); } }

        // Large fish pointing vertically can leave less than 0.70 units of clearance.
        // Keep the inset interval ordered, including when the safe region collapses to a point.
        float insetY = MathF.Min(0.35f, (maxY - minY) * 0.5f);
        float safeMinY = minY + insetY;
        float safeMaxY = MathF.Max(safeMinY, maxY - insetY);
        if (pos.Y > maxY)
        {
            pos.Y = maxY;
            vel.Y = -MathF.Min(0.22f, MathF.Abs(vel.Y) * 0.45f);
            hit = true; edgeNormal.Y = -1f;
            if (isBig) { fleeTarget.Y = Math.Clamp(fleeTarget.Y, safeMinY, safeMaxY); wanderTarget.Y = Math.Clamp(wanderTarget.Y, safeMinY, safeMaxY); }
        }
        else if (pos.Y < minY)
        {
            pos.Y = minY;
            vel.Y = MathF.Min(0.22f, MathF.Abs(vel.Y) * 0.45f);
            hit = true; edgeNormal.Y = 1f;
            if (isBig) { fleeTarget.Y = Math.Clamp(fleeTarget.Y, safeMinY, safeMaxY); wanderTarget.Y = Math.Clamp(wanderTarget.Y, safeMinY, safeMaxY); }
        }

        if (pos.Z > maxZ)
        {
            pos.Z = maxZ;
            // Push cleanly back & sideways away from the front glass so no koi ever gets glued nose-first to +Z
            vel.Z = -MathF.Max(minReb * 1.15f, MathF.Abs(vel.Z) * boost);
            if (MathF.Abs(vel.X) < 0.45f) vel.X += (pos.X >= 0f ? -0.65f : 0.65f);
            hit = true; edgeNormal.Z = -1f;
            if (isBig) { fleeTarget.Z = MathF.Min(fleeTarget.Z, -0.45f); wanderTarget.Z = MathF.Min(wanderTarget.Z, -0.45f); }
        }
        else if (pos.Z < minZ)
        {
            pos.Z = minZ;
            vel.Z = MathF.Max(minReb, MathF.Abs(vel.Z) * boost);
            hit = true; edgeNormal.Z = 1f;
            if (isBig) { fleeTarget.Z = MathF.Max(fleeTarget.Z, 0.15f); wanderTarget.Z = MathF.Max(wanderTarget.Z, 0.15f); }
        }
        if (hit && edgeNormal.LengthSquared() > 0.001f) edgeNormal = Vector3.Normalize(edgeNormal);
        return hit;
    }

    // ---------------------------------------------------------------------
    // Fast Unsafe Scene Rendering Pipeline (Background BelowNormal Thread)
    // ---------------------------------------------------------------------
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
            // Smoothly scale ONLY the water wall/floor opacity from 0..100% while keeping koi, rocks, plants & bubbles razor-sharp!
            if (!opaqueTank)
            {
                fixed (byte* fbBg = workBuffer)
                {
                    int totalBytes = width * height * 4;
                    for (int idx = 3; idx < totalBytes; idx += 4) fbBg[idx] = bgAlpha;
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

        DrawWaterSurfaceAndRipples(light);
        if (opaqueTank) return;
        fixed (byte* fbOut = workBuffer)
        {
            int totalBytes = width * height * 4;
            for (int idx = 0; idx < totalBytes; idx += 4)
            {
                int a = fbOut[idx + 3];
                if (a < 255)
                {
                    fbOut[idx + 0] = (byte)((fbOut[idx + 0] * a + 127) / 255);
                    fbOut[idx + 1] = (byte)((fbOut[idx + 1] * a + 127) / 255);
                    fbOut[idx + 2] = (byte)((fbOut[idx + 2] * a + 127) / 255);
                }
            }
        }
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

    void DrawWaterSurfaceAndRipples(bool light)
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
                    float pa = a * shimmerByX[x];
                    byte* px = row + x * 4;
                    int b = px[0] + (int)(addB * pa);
                    int g = px[1] + (int)(addG * pa);
                    int r = px[2] + (int)(addR * pa);
                    px[0] = b > 255 ? (byte)255 : (byte)b;
                    px[1] = g > 255 ? (byte)255 : (byte)g;
                    px[2] = r > 255 ? (byte)255 : (byte)r;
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
                        int newA = dst[3] + (int)(a * 140f);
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
                    if (!light)
                    {
                        dst[0] = (byte)Math.Min(255, dst[0] + gb * a);
                        dst[1] = (byte)Math.Min(255, dst[1] + gg * a);
                        dst[2] = (byte)Math.Min(255, dst[2] + gr * a);
                    }
                    else
                    {
                        float invA = 1f - a;
                        dst[0] = (byte)Math.Clamp((int)(dst[0] * invA + gb * a), 0, 255);
                        dst[1] = (byte)Math.Clamp((int)(dst[1] * invA + gg * a), 0, 255);
                        dst[2] = (byte)Math.Clamp((int)(dst[2] * invA + gr * a), 0, 255);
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
                    if (!light)
                    {
                        dst[0] = (byte)Math.Min(255, dst[0] + sb * a * 0.88f);
                        dst[1] = (byte)Math.Min(255, dst[1] + sg * a * 0.88f);
                        dst[2] = (byte)Math.Min(255, dst[2] + sr * a * 0.88f);
                        int newA = dst[3] + (int)(a * 165f);
                        dst[3] = newA > 255 ? (byte)255 : (byte)newA;
                    }
                    else
                    {
                        // Luminous screen-blended starlight on light pond: brightens cleanly without muddy spots
                        float inv = 1f - a;
                        dst[0] = (byte)Math.Min(255, dst[0] * inv + sb * a + (255f - dst[0]) * star * alpha * 0.35f);
                        dst[1] = (byte)Math.Min(255, dst[1] * inv + sg * a + (255f - dst[1]) * star * alpha * 0.35f);
                        dst[2] = (byte)Math.Min(255, dst[2] * inv + sr * a + (255f - dst[2]) * star * alpha * 0.35f);
                        int newA = dst[3] + (int)(a * 145f);
                        dst[3] = newA > 255 ? (byte)255 : (byte)newA;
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
                        px[3] = 255;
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
                            px[3] = 255;
                        }
                    }
                }
            }
        }
    }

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
    static byte[] BuildBackWallBuffer(int w, int h, bool light, bool classic = false)
    {
        var buf = new byte[w * h * 4];
        // classic=false: 清泉冰青 / 幽蓝墨青; classic=true: 经典宋瓷墨青
        Vector3 cTop = classic
            ? (light ? new Vector3(178, 198, 194) : new Vector3(28, 55, 61))
            : (light ? new Vector3(204, 227, 238) : new Vector3(24, 62, 78));
        Vector3 cMid = classic
            ? (light ? new Vector3(157, 183, 179) : new Vector3(14, 34, 40))
            : (light ? new Vector3(184, 214, 228) : new Vector3(11, 35, 50));
        Vector3 cBot = classic
            ? (light ? new Vector3(122, 150, 148) : new Vector3(6, 17, 21))
            : (light ? new Vector3(146, 182, 198) : new Vector3(5, 16, 27));

        for (int y = 0; y < h; y++)
        {
            float fy = (float)y / Math.Max(1, h - 1);
            Vector3 baseCol = fy < 0.55f
                ? Vector3.Lerp(cTop, cMid, fy / 0.55f)
                : Vector3.Lerp(cMid, cBot, (fy - 0.55f) / 0.45f);
            int row = y * w * 4;
            for (int x = 0; x < w; x++)
            {
                float fx = (float)x / Math.Max(1, w - 1);
                float m1 = MathF.Exp(-((fx - 0.57f) * (fx - 0.57f) / 0.16f + (fy - 0.22f) * (fy - 0.22f) / 0.18f));
                float m2 = MathF.Exp(-((fx - 0.22f) * (fx - 0.22f) / 0.12f + (fy - 0.72f) * (fy - 0.72f) / 0.14f));
                Vector3 col = light
                    ? Vector3.Lerp(baseCol, classic ? new Vector3(124, 148, 148) : new Vector3(162, 198, 214), m1 * 0.09f + m2 * 0.07f)
                    : Vector3.Lerp(baseCol, classic ? new Vector3(110, 178, 172) : new Vector3(68, 152, 178), m1 * 0.15f + m2 * 0.07f);

                // Subtle diagonal Tyndall underwater god rays from upper-right water surface (zero runtime cost).
                float rayCoord = (fx - 0.64f) + fy * 0.34f;
                float ray1 = MathF.Exp(-MathF.Pow((rayCoord + 0.02f) / 0.11f, 2f));
                float ray2 = MathF.Exp(-MathF.Pow((rayCoord - 0.19f) / 0.075f, 2f)) * 0.72f;
                float ray3 = MathF.Exp(-MathF.Pow((rayCoord + 0.26f) / 0.09f, 2f)) * 0.45f;
                float rayFade = MathF.Pow(1f - fy, 1.35f) * (ray1 + ray2 + ray3);
                Vector3 rayTint = classic
                    ? (light ? new Vector3(236, 246, 244) : new Vector3(122, 186, 180))
                    : (light ? new Vector3(232, 246, 252) : new Vector3(118, 198, 218));
                col = Vector3.Lerp(col, rayTint, Math.Clamp(rayFade * (light ? (classic ? 0.18f : 0.11f) : 0.17f), 0f, 0.22f));

                // Soft Song-dynasty distant misty ink-wash mountain ridge for foreground/background depth.
                float ridgeY = 0.76f
                    - 0.09f * MathF.Exp(-MathF.Pow((fx - 0.24f) / 0.18f, 2f))
                    - 0.06f * MathF.Exp(-MathF.Pow((fx - 0.74f) / 0.22f, 2f))
                    - 0.025f * MathF.Sin(fx * 9.5f + 0.8f);
                if (fy > ridgeY)
                {
                    float depth = Math.Clamp((fy - ridgeY) / 0.16f, 0f, 1f);
                    float mist = depth * (1f - depth * 0.35f) * (light ? 0.14f : 0.20f);
                    Vector3 ridgeCol = classic
                        ? (light ? new Vector3(112, 138, 140) : new Vector3(8, 22, 27))
                        : (light ? new Vector3(142, 176, 194) : new Vector3(7, 20, 32));
                    col = Vector3.Lerp(col, ridgeCol, mist);
                }

                int idx = row + x * 4;
                buf[idx + 0] = (byte)Math.Clamp(col.Z, 0, 255);
                buf[idx + 1] = (byte)Math.Clamp(col.Y, 0, 255);
                buf[idx + 2] = (byte)Math.Clamp(col.X, 0, 255);
                buf[idx + 3] = 255;
            }
        }
        return buf;
    }

    static float OrganicBlob(float u, float v, float cu, float cv, float ru, float rv, float tilt, float warpAmt)
    {
        // Domain-warped organic ink-wash mask (breaks rigid ellipse symmetry)
        float wu = u + (MathF.Sin(v * 15.0f + u * 6.5f) * 0.55f + MathF.Cos(v * 23.0f - u * 9.0f) * 0.45f) * warpAmt;
        float wv = v + (MathF.Cos(u * 13.5f + v * 7.5f) * 0.55f + MathF.Sin(u * 21.0f - v * 11.0f) * 0.45f) * warpAmt * 1.15f;
        float du = wu - cu;
        float dv = wv - cv;
        float c = MathF.Cos(tilt), s = MathF.Sin(tilt);
        float rx = (du * c - dv * s) / ru;
        float ry = (du * s + dv * c) / rv;
        float d2 = rx * rx + ry * ry;
        return d2 >= 1f ? 0f : (1f - d2) * (1f - d2 * 0.35f);
    }

    static uint[] BuildChineseKoiTexture(int size, int variant = 0)
    {
        var tex = new uint[size * size];
        for (int y = 0; y < size; y++)
        {
            float v = (float)y / size;
            float belly = MathF.Exp(-MathF.Pow((v - 0.75f) / 0.16f, 2f));
            float dorsal = MathF.Exp(-MathF.Pow((v - 0.25f) / 0.20f, 2f));
            float r, g, b;
            if (variant == 1) // 招财鎏金：高光香槟金 + 珍珠白腹
            {
                r = 255f - belly * 4f;
                g = 232f + belly * 16f;
                b = 148f + belly * 86f;
            }
            else if (variant == 3) // 冰瓷青鲤：清透天青白瓷底 + 玉白鱼腹
            {
                r = 238f + belly * 12f;
                g = 246f + belly * 6f;
                b = 252f - belly * 4f;
            }
            else if (variant == 4) // 琉璃金鲤：纯净冰玉珍珠白底（与普通黄鱼彻底拉开色系）
            {
                r = 246f + belly * 8f;
                g = 250f + belly * 5f;
                b = 254f;
            }
            else if (variant == 5) // 墨玉金龙：温润玄墨青玉底 + 银玉腹（深色模式也有通透立体感）
            {
                r = 48f + belly * 72f;
                g = 72f + belly * 82f;
                b = 84f + belly * 88f;
            }
            else // 经典红白 / 水墨昭和：宣纸玉白底
            {
                r = 252f - belly * 30f;
                g = 249f - belly * 22f;
                b = 244f - belly * 15f;
            }

            for (int x = 0; x < size; x++)
            {
                float u = (float)x / size;
                float pr = r, pg = g, pb = b;

                if (variant == 1) // 02 招财鎏金：流云赤金背脊 + 香槟金侧身 + 金属珠光
                {
                    float goldFlow = MathF.Max(
                        OrganicBlob(u, v, 0.24f, 0.24f, 0.22f, 0.22f, 0.25f, 0.032f),
                        MathF.Max(
                            OrganicBlob(u, v, 0.56f, 0.27f, 0.26f, 0.23f, -0.22f, 0.036f),
                            OrganicBlob(u, v, 0.84f, 0.23f, 0.16f, 0.19f, 0.18f, 0.028f)));
                    float ridge = MathF.Max(0f, dorsal * (0.45f + 0.55f * goldFlow));
                    if (ridge > 0.02f)
                    {
                        float k = MathF.Min(0.92f, ridge * 1.25f);
                        // Warm luminous amber-gold (high brightness, zero muddy brown)
                        pr = pr * (1f - k) + 252f * k;
                        pg = pg * (1f - k) + 184f * k;
                        pb = pb * (1f - k) + 46f * k;
                    }
                    // Warm vermilion-gold accent along head & shoulder
                    float sheen = OrganicBlob(u, v, 0.34f, 0.22f, 0.16f, 0.13f, -0.30f, 0.024f);
                    if (sheen > 0.05f)
                    {
                        float k = MathF.Min(0.55f, sheen * 0.85f);
                        pr = pr * (1f - k) + 246f * k;
                        pg = pg * (1f - k) + 132f * k;
                        pb = pb * (1f - k) + 28f * k;
                    }
                }
                else if (variant == 2) // 03 水墨昭和：斜向泼墨黑流云 + 朱砂绯红点缀
                {
                    float hi = MathF.Max(
                        OrganicBlob(u, v, 0.17f, 0.23f, 0.14f, 0.19f, 0.32f, 0.030f),
                        MathF.Max(
                            OrganicBlob(u, v, 0.52f, 0.28f, 0.19f, 0.21f, -0.40f, 0.038f),
                            OrganicBlob(u, v, 0.84f, 0.24f, 0.12f, 0.16f, 0.25f, 0.026f)));
                    if (hi > 0.02f)
                    {
                        float k = MathF.Min(1f, hi * 1.55f);
                        pr = pr * (1f - k) + 228f * k;
                        pg = pg * (1f - k) + 52f * k;
                        pb = pb * (1f - k) + 24f * k;
                    }
                    // Flowing asymmetrical sumi ink strokes sweeping diagonally across spine
                    float sumi = MathF.Max(
                        OrganicBlob(u, v, 0.34f, 0.21f, 0.13f, 0.23f, 0.62f, 0.042f),
                        MathF.Max(
                            OrganicBlob(u, v, 0.69f, 0.29f, 0.14f, 0.22f, -0.58f, 0.042f),
                            OrganicBlob(u, v, 0.10f, 0.28f, 0.055f, 0.09f, 0.45f, 0.020f)));
                    if (sumi > 0.06f)
                    {
                        float k = MathF.Min(0.92f, sumi * 1.75f);
                        pr = pr * (1f - k) + 22f * k;
                        pg = pg * (1f - k) + 25f * k;
                        pb = pb * (1f - k) + 34f * k;
                    }
                }
                else if (variant == 3) // 04 冰瓷青鲤 (Asagi)：天青蓝背脊网纹 + 体侧珊瑚绯红晕染
                {
                    float blueMask = MathF.Exp(-MathF.Pow((v - 0.25f) / 0.17f, 2f)) *
                        Math.Clamp((u - 0.11f) / 0.12f, 0f, 1f) *
                        Math.Clamp((0.97f - u) / 0.10f, 0f, 1f);
                    // Add gentle organic edge wave to the celadon saddle
                    float waveEdge = 0.88f + 0.12f * MathF.Sin(u * 18f + v * 12f);
                    float bK = MathF.Min(0.95f, blueMask * waveEdge * 1.15f);
                    if (bK > 0.02f)
                    {
                        // Ice-porcelain celadon blue (#5C9ED6 -> #3570A8 along spine)
                        float deep = MathF.Exp(-MathF.Pow((v - 0.25f) / 0.085f, 2f));
                        float cr = 112f - deep * 44f;
                        float cg = 176f - deep * 46f;
                        float cb = 224f - deep * 24f;
                        pr = pr * (1f - bK) + cr * bK;
                        pg = pg * (1f - bK) + cg * bK;
                        pb = pb * (1f - bK) + cb * bK;
                    }
                    // Delicate coral-vermilion blush along lateral flanks & cheeks (classic Asagi)
                    float flank = MathF.Max(
                        OrganicBlob(u, v, 0.20f, 0.43f, 0.14f, 0.09f, -0.15f, 0.024f),
                        MathF.Max(
                            OrganicBlob(u, v, 0.20f, 0.07f, 0.14f, 0.09f, 0.15f, 0.024f),
                            MathF.Max(
                                OrganicBlob(u, v, 0.56f, 0.46f, 0.26f, 0.075f, 0.08f, 0.028f),
                                OrganicBlob(u, v, 0.56f, 0.04f, 0.26f, 0.075f, -0.08f, 0.028f))));
                    if (flank > 0.03f)
                    {
                        float fk = MathF.Min(0.82f, flank * 1.35f) * (1f - belly * 0.5f);
                        pr = pr * (1f - fk) + 242f * fk;
                        pg = pg * (1f - fk) + 88f * fk;
                        pb = pb * (1f - fk) + 64f * fk;
                    }
                }
                else if (variant == 4) // 05 琉璃金鲤：纯珍珠白玉身 + 细长鎏金龙脊线 + 额顶金印（高反差白金贵族感）
                {
                    float crown = OrganicBlob(u, v, 0.16f, 0.25f, 0.09f, 0.10f, 0f, 0.016f);
                    float spineDist = MathF.Abs(v - (0.25f + MathF.Sin(u * 10f) * 0.018f));
                    float goldRibbon = u > 0.12f && u < 0.88f ? Math.Clamp(1f - spineDist / 0.068f, 0f, 1f) : 0f;
                    float goldMark = MathF.Max(crown * 1.25f, goldRibbon * 0.96f);
                    if (goldMark > 0.03f)
                    {
                        float k = MathF.Min(0.96f, goldMark);
                        pr = pr * (1f - k) + 255f * k;
                        pg = pg * (1f - k) + 206f * k;
                        pb = pb * (1f - k) + 52f * k;
                    }
                    // Delicate champagne-gold shimmer filigree along upper shoulders
                    float filigree = MathF.Max(
                        OrganicBlob(u, v, 0.44f, 0.35f, 0.16f, 0.035f, -0.18f, 0.014f),
                        OrganicBlob(u, v, 0.44f, 0.15f, 0.16f, 0.035f, 0.18f, 0.014f));
                    if (filigree > 0.04f)
                    {
                        float fk = MathF.Min(0.68f, filigree * 1.15f);
                        pr = pr * (1f - fk) + 255f * fk;
                        pg = pg * (1f - fk) + 224f * fk;
                        pb = pb * (1f - fk) + 112f * fk;
                    }
                }
                else if (variant == 5) // 06 墨玉金龙：青墨玉底 + 背脊及双侧体表流金龙云纹
                {
                    float spineDist = MathF.Abs(v - (0.25f + MathF.Sin(u * 11f) * 0.026f));
                    float spineRibbon = u > 0.08f && u < 0.90f ? Math.Clamp(1f - spineDist / 0.062f, 0f, 1f) : 0f;
                    float sideGold = MathF.Max(
                        MathF.Max(
                            OrganicBlob(u, v, 0.26f, 0.41f, 0.15f, 0.075f, -0.22f, 0.022f),
                            OrganicBlob(u, v, 0.58f, 0.43f, 0.19f, 0.068f, 0.18f, 0.024f)),
                        MathF.Max(
                            OrganicBlob(u, v, 0.26f, 0.09f, 0.15f, 0.075f, 0.22f, 0.022f),
                            OrganicBlob(u, v, 0.58f, 0.07f, 0.19f, 0.068f, -0.18f, 0.024f)));
                    float dragonGold = MathF.Max(
                        MathF.Max(spineRibbon * 0.92f, sideGold * 0.85f),
                        MathF.Max(
                            OrganicBlob(u, v, 0.18f, 0.25f, 0.13f, 0.13f, 0.16f, 0.024f),
                            OrganicBlob(u, v, 0.50f, 0.25f, 0.20f, 0.11f, -0.18f, 0.026f)));
                    if (dragonGold > 0.03f)
                    {
                        float k = MathF.Min(0.96f, dragonGold * 1.55f) * (1f - belly * 0.40f);
                        pr = pr * (1f - k) + 244f * k;
                        pg = pg * (1f - k) + 200f * k;
                        pb = pb * (1f - k) + 86f * k;
                    }
                }
                else // 01 经典红白 (Kohaku)：瓷白底 + 流动朱砂红云斑 + 精致墨点
                {
                    float hi = MathF.Max(
                        OrganicBlob(u, v, 0.15f, 0.25f, 0.13f, 0.19f, 0.18f, 0.024f),
                        MathF.Max(
                            OrganicBlob(u, v, 0.44f, 0.24f, 0.21f, 0.25f, -0.22f, 0.032f),
                            MathF.Max(
                                OrganicBlob(u, v, 0.76f, 0.26f, 0.16f, 0.21f, 0.20f, 0.028f),
                                OrganicBlob(u, v, 0.90f, 0.25f, 0.10f, 0.14f, 0f, 0.018f))));
                    if (hi > 0.02f)
                    {
                        float k = MathF.Min(1f, hi * 1.50f);
                        pr = pr * (1f - k) + 234f * k;
                        pg = pg * (1f - k) + 56f * k;
                        pb = pb * (1f - k) + 24f * k;
                    }

                    float sumi = MathF.Max(
                        MathF.Max(EllipseMask(u, v, 0.30f, 0.14f, 0.028f, 0.022f), EllipseMask(u, v, 0.31f, 0.37f, 0.025f, 0.019f)),
                        MathF.Max(EllipseMask(u, v, 0.65f, 0.17f, 0.028f, 0.022f), EllipseMask(u, v, 0.67f, 0.34f, 0.024f, 0.018f)));
                    if (sumi > 0.1f)
                    {
                        float k = MathF.Min(0.88f, sumi * 1.6f);
                        pr *= 1f - k; pg *= 1f - k; pb *= 1f - k;
                    }
                }

                // Delicate reticulated scale luster (enhanced porcelain net on Asagi, metallic glint on Gold)
                if (u > 0.18f && belly < 0.75f)
                {
                    float sx = u * 26f;
                    float sy = v * 26f + ((int)sx % 2) * 0.5f;
                    float fx = sx - MathF.Floor(sx) - 0.5f;
                    float fy = sy - MathF.Floor(sy) - 0.5f;
                    float d = MathF.Sqrt(fx * fx + fy * fy);
                    if (d > 0.35f && d < 0.47f)
                    {
                        float scaleBoost = variant is 3 or 5 ? 0.30f : (variant is 1 or 4 ? 0.26f : 0.18f);
                        float edge = (1f - belly) * scaleBoost;
                        if (variant == 3)
                        {
                            // Crisp icy-white porcelain scale rim on Asagi back
                            pr = Math.Clamp(pr + (fx > 0 ? -24f : 42f) * edge, 0, 255);
                            pg = Math.Clamp(pg + (fx > 0 ? -16f : 44f) * edge, 0, 255);
                            pb = Math.Clamp(pb + (fx > 0 ? -8f : 48f) * edge, 0, 255);
                        }
                        else if (variant == 1)
                        {
                            // Metallic gold scale sparkle
                            pr = Math.Clamp(pr + (fx > 0 ? -28f : 36f) * edge, 0, 255);
                            pg = Math.Clamp(pg + (fx > 0 ? -24f : 32f) * edge, 0, 255);
                            pb = Math.Clamp(pb + (fx > 0 ? -18f : 26f) * edge, 0, 255);
                        }
                        else
                        {
                            pr = Math.Clamp(pr + (fx > 0 ? -36f : 18f) * edge, 0, 255);
                            pg = Math.Clamp(pg + (fx > 0 ? -30f : 16f) * edge, 0, 255);
                            pb = Math.Clamp(pb + (fx > 0 ? -24f : 14f) * edge, 0, 255);
                        }
                    }
                }

                tex[y * size + x] = 0xFF000000u | ((uint)Math.Clamp((int)pr, 0, 255) << 16) | ((uint)Math.Clamp((int)pg, 0, 255) << 8) | (uint)Math.Clamp((int)pb, 0, 255);
            }
        }
        return tex;
    }

    static uint[] BuildMiniKoiTexture(int size, int variant)
    {
        var tex = new uint[size * size];
        for (int y = 0; y < size; y++)
        {
            float v = (float)y / size;
            float belly = Math.Clamp((v - 0.48f) / 0.45f, 0f, 1f);
            for (int x = 0; x < size; x++)
            {
                float u = (float)x / size;
                float r = 252f - belly * 8f, g = 248f - belly * 6f, b = 240f - belly * 4f;
                if (variant == 0)
                {
                    float hi = MathF.Max(EllipseMask(u, v, 0.18f, 0.25f, 0.17f, 0.27f),
                        MathF.Max(EllipseMask(u, v, 0.53f, 0.25f, 0.23f, 0.31f), EllipseMask(u, v, 0.84f, 0.25f, 0.15f, 0.23f)));
                    float blend = Math.Clamp(hi * 1.45f, 0f, 1f);
                    r = r * (1f - blend) + (234f - u * 14f) * blend;
                    g = g * (1f - blend) + (62f + u * 18f) * blend;
                    b = b * (1f - blend) + 26f * blend;
                }
                else if (variant == 1)
                {
                    float dorsal = Math.Clamp((0.62f - v) / 0.28f, 0f, 1f);
                    r = r * (1f - dorsal) + (246f - u * 14f) * dorsal;
                    g = g * (1f - dorsal) + (132f + u * 48f) * dorsal;
                    b = b * (1f - dorsal) + (34f + u * 18f) * dorsal;
                }
                else
                {
                    float hi = Math.Clamp(EllipseMask(u, v, 0.19f, 0.25f, 0.16f, 0.25f) * 1.45f, 0f, 1f);
                    float sumi = Math.Clamp(EllipseMask(u, v, 0.56f, 0.25f, 0.16f, 0.20f) * 1.45f, 0f, 1f);
                    r = r * (1f - hi) + 232f * hi;
                    g = g * (1f - hi) + 60f * hi;
                    b = b * (1f - hi) + 26f * hi;
                    r = r * (1f - sumi) + 34f * sumi;
                    g = g * (1f - sumi) + 39f * sumi;
                    b = b * (1f - sumi) + 46f * sumi;
                }
                float scale = (u > 0.22f && u < 0.90f) ? MathF.Sin(u * MathF.PI * 22f) * MathF.Sin(v * MathF.PI * 16f) * 5.5f : 0f;
                float gill = MathF.Exp(-MathF.Pow((u - 0.23f) / 0.022f, 2f)) * (1f - MathF.Abs(v - 0.36f) * 2.2f);
                float shade = 1f - MathF.Max(0f, gill) * 0.14f;
                tex[y * size + x] = 0xFF000000u
                    | ((uint)Math.Clamp((int)(r * shade + scale), 0, 255) << 16)
                    | ((uint)Math.Clamp((int)(g * shade + scale), 0, 255) << 8)
                    | (uint)Math.Clamp((int)(b * shade + scale * 0.8f), 0, 255);
            }
        }
        return tex;
    }

    static uint[] BuildChineseFinTexture(int size, bool isTail, int variant = 0)
    {
        var tex = new uint[size * size];
        for (int y = 0; y < size; y++)
        {
            float fy = (float)y / size;
            for (int x = 0; x < size; x++)
            {
                float distFromRoot = 1f - (float)x / size;
                float r, g, b, a;
                switch (variant)
                {
                    case 1: // 招财鎏金：赤金根部 -> 香槟金薄纱
                        r = 242f + distFromRoot * 13f;
                        g = 172f + distFromRoot * 74f;
                        b = 46f + distFromRoot * 158f;
                        a = isTail ? Math.Clamp(0.92f - distFromRoot * 0.76f, 0.14f, 0.94f) : Math.Clamp(0.86f - distFromRoot * 0.74f, 0.08f, 0.88f);
                        break;
                    case 2: // 水墨昭和：烟墨根部 -> 宣纸银白薄纱
                        r = 56f + distFromRoot * 188f;
                        g = 62f + distFromRoot * 184f;
                        b = 70f + distFromRoot * 178f;
                        a = isTail ? Math.Clamp(0.94f - distFromRoot * 0.78f, 0.14f, 0.95f) : Math.Clamp(0.88f - distFromRoot * 0.76f, 0.08f, 0.89f);
                        break;
                    case 3: // 冰瓷青鲤：天青瓷根部 -> 冰白薄纱
                        r = 148f + distFromRoot * 102f;
                        g = 198f + distFromRoot * 54f;
                        b = 232f + distFromRoot * 23f;
                        a = isTail ? Math.Clamp(0.90f - distFromRoot * 0.76f, 0.13f, 0.92f) : Math.Clamp(0.84f - distFromRoot * 0.74f, 0.08f, 0.86f);
                        break;
                    case 4: // 琉璃金鲤：冰白玉透纱 + 鎏金丝脉
                        r = 244f + distFromRoot * 11f;
                        g = 248f + distFromRoot * 7f;
                        b = 254f;
                        a = isTail ? Math.Clamp(0.88f - distFromRoot * 0.64f, 0.18f, 0.92f) : Math.Clamp(0.82f - distFromRoot * 0.62f, 0.12f, 0.86f);
                        break;
                    case 5: // 墨玉金龙：玄墨青玉飘尾 + 暗金描边丝脉
                        r = 24f + distFromRoot * 52f;
                        g = 32f + distFromRoot * 58f;
                        b = 38f + distFromRoot * 62f;
                        a = isTail ? Math.Clamp(0.95f - distFromRoot * 0.72f, 0.18f, 0.96f) : Math.Clamp(0.90f - distFromRoot * 0.70f, 0.12f, 0.91f);
                        break;
                    default: // 经典红白：朱砂根部 -> 宣纸透白纱
                        r = (isTail ? 222f : 228f) + distFromRoot * (isTail ? 33f : 27f);
                        g = (isTail ? 52f : 68f) + distFromRoot * (isTail ? 195f : 182f);
                        b = (isTail ? 20f : 32f) + distFromRoot * (isTail ? 226f : 214f);
                        a = isTail ? Math.Clamp(0.95f - distFromRoot * 0.78f, 0.14f, 0.96f) : Math.Clamp(0.88f - distFromRoot * 0.76f, 0.08f, 0.90f);
                        break;
                }

                float fanY = (fy - 0.5f) * (1f + distFromRoot * 0.35f);
                float primaryRay = MathF.Pow(MathF.Abs(MathF.Sin(fanY * 42f)), 6f);
                float fineFilament = MathF.Pow(MathF.Abs(MathF.Sin(fanY * 84f + 0.6f)), 8f) * 0.55f;
                float rayMask = Math.Clamp(primaryRay + fineFilament, 0f, 1f);
                if (rayMask > 0.04f)
                {
                    float k = rayMask * (1f - distFromRoot * 0.58f) * 0.44f;
                    if (variant is 4 or 5)
                    {
                        r = r * (1f - k) + 252f * k;
                        g = g * (1f - k) + 216f * k;
                        b = b * (1f - k) + 114f * k;
                    }
                    else
                    {
                        r *= 1f - k * 0.18f; g *= 1f - k * 0.34f; b *= 1f - k * 0.38f;
                    }
                    a = MathF.Min(1f, a + rayMask * 0.14f * (1f - distFromRoot * 0.7f));
                }
                float hem = MathF.Exp(-MathF.Pow((distFromRoot - 0.90f) / 0.08f, 2f));
                if (hem > 0.05f)
                {
                    float hk = hem * 0.32f;
                    if (variant is 4 or 5)
                    {
                        r = r * (1f - hk) + 255f * hk; g = g * (1f - hk) + 232f * hk; b = b * (1f - hk) + 168f * hk;
                    }
                    else
                    {
                        r = r * (1f - hk) + 252f * hk; g = g * (1f - hk) + 252f * hk; b = b * (1f - hk) + 255f * hk;
                    }
                    a = MathF.Min(0.95f, a + hem * 0.08f);
                }

                tex[y * size + x] = ((uint)Math.Clamp((int)(a * 255), 0, 255) << 24)
                    | ((uint)Math.Clamp((int)r, 0, 255) << 16)
                    | ((uint)Math.Clamp((int)g, 0, 255) << 8)
                    | (uint)Math.Clamp((int)b, 0, 255);
            }
        }
        return tex;
    }

    static uint[] BuildPlantLeafTexture(int size, int variant)
    {
        var tex = new uint[size * size];
        Vector3 rootCol = variant switch { 1 => new Vector3(36, 94, 72), 2 => new Vector3(28, 80, 62), _ => new Vector3(24, 74, 60) };
        Vector3 midCol = variant switch { 1 => new Vector3(72, 152, 104), 2 => new Vector3(54, 128, 92), _ => new Vector3(46, 122, 92) };
        Vector3 tipCol = variant switch { 1 => new Vector3(132, 198, 134), 2 => new Vector3(96, 168, 118), _ => new Vector3(94, 168, 124) };
        for (int y = 0; y < size; y++)
        {
            float v = (float)y / Math.Max(1, size - 1);
            float frac = 1f - v;
            Vector3 baseCol = frac < 0.52f ? Vector3.Lerp(rootCol, midCol, frac / 0.52f) : Vector3.Lerp(midCol, tipCol, (frac - 0.52f) / 0.48f);
            for (int x = 0; x < size; x++)
            {
                float u = (float)x / Math.Max(1, size - 1);
                float distCenter = MathF.Abs(u - 0.5f) * 2f;
                float midrib = MathF.Exp(-distCenter * distCenter * 38f) * (1f - frac * 0.35f);
                float veins = variant == 2 ? MathF.Sin((frac * 16f - distCenter * 5.2f) * MathF.PI) * 0.5f + 0.5f : MathF.Sin(u * MathF.PI * 12f) * 0.5f + 0.5f;
                float translucentEdge = MathF.Pow(distCenter, 2.2f) * (0.28f + frac * 0.42f);
                Vector3 col = baseCol + new Vector3(16f, 26f, 14f) * midrib * 0.55f + new Vector3(10f, 18f, 10f) * (veins - 0.5f) * (variant == 2 ? 0.32f : 0.22f) + new Vector3(18f, 28f, 16f) * translucentEdge;
                float grain = MathF.Sin(u * 19f + frac * 11f) * MathF.Cos(frac * 23f - u * 7f) * 4.5f;
                tex[y * size + x] = 0xFF000000u
                    | ((uint)Math.Clamp((int)(col.X + grain), 0, 255) << 16)
                    | ((uint)Math.Clamp((int)(col.Y + grain * 1.2f), 0, 255) << 8)
                    | (uint)Math.Clamp((int)(col.Z + grain * 0.8f), 0, 255);
            }
        }
        return tex;
    }

    static uint[] BuildRockeryTexture(int size)
    {
        // Blue-jade Qinglong slate with crisp diagonal white quartz veins (legible in dark mode, refined mineral blue-grey in light mode).
        var tex = new uint[size * size];
        for (int y = 0; y < size; y++)
        {
            float fy = (float)y / size;
            float br = 132f - fy * 52f;
            float bg = 166f - fy * 58f;
            float bb = 174f - fy * 54f;
            float strata = MathF.Sin(fy * 42f) * 11f + MathF.Sin(fy * 17f) * 8f;
            for (int x = 0; x < size; x++)
            {
                float fx = (float)x / size;
                float diag = fx * 2.4f + fy * 1.7f + MathF.Sin(fy * 12f) * 0.14f;
                float vein = MathF.Pow(MathF.Max(0f, 1f - MathF.Abs(MathF.Sin(diag * 7.5f)) * 7.5f), 2f);
                float ridgeLight = fy < 0.28f ? (0.28f - fy) * 145f : 0f;
                float grain = MathF.Sin(fx * 29f + fy * 21f) * 5f;
                float r = br + strata + grain + ridgeLight + vein * 72f;
                float g = bg + strata + grain + ridgeLight + vein * 66f;
                float b = bb + strata + grain + ridgeLight + vein * 60f;
                tex[y * size + x] = 0xFF000000u | ((uint)Math.Clamp((int)r, 0, 255) << 16) | ((uint)Math.Clamp((int)g, 0, 255) << 8) | (uint)Math.Clamp((int)b, 0, 255);
            }
        }
        return tex;
    }

    static uint[] BuildSubstrateTexture(int size)
    {
        var tex = new uint[size * size];
        var rng = new Random(1024);
        for (int i = 0; i < tex.Length; i++)
        {
            int b = 34 + rng.Next(44);
            int warm = rng.Next(100) > 70 ? 10 : 2;
            tex[i] = 0xFF000000u | ((uint)(b + warm) << 16) | ((uint)(b + warm - 1) << 8) | (uint)(b + 4);
        }
        return tex;
    }

    static float EllipseMask(float x, float y, float cx, float cy, float rx, float ry)
    {
        float dx = (x - cx) / rx, dy = (y - cy) / ry;
        float d2 = dx * dx + dy * dy;
        return d2 >= 1f ? 0f : 1f - d2;
    }

    static float RandFloat() => (float)Random.Shared.NextDouble();
    static Vector3 SafeNormalize(Vector3 v, Vector3 fallback) => v.LengthSquared() > 1e-8f ? Vector3.Normalize(v) : fallback;

    public void Dispose()
    {
        lock (inputLock)
        {
            if (disposed) return;
            disposed = true;
            if (workerThread == null) frameSignal.Dispose();
            else if (!workerFailed) frameSignal.Set();
        }
        // The worker owns its managed scene buffers and disposes frameSignal
        // in WorkerLoop.finally. Detaching needs no UI-thread Join, even if a
        // frame is still finishing; it never accesses pixelStream or bitmap.
        pixelStream?.Dispose();
    }

    // ---------------------------------------------------------------------
    // Internal Data Types
    // ---------------------------------------------------------------------
    enum KoiBehavior { Cruise, Feed, Flee }

    sealed class MeshData
    {
        internal Vector3[] Positions = Array.Empty<Vector3>();
        internal Vector3[] Normals = Array.Empty<Vector3>();
        internal Vector2[] Uvs = Array.Empty<Vector2>();
        internal int[] Indices = Array.Empty<int>();

        internal static MeshData Create(Vector3[] pos, Vector2[] uvs, int[] indices)
        {
            var m = new MeshData { Positions = pos, Uvs = uvs, Indices = indices, Normals = new Vector3[pos.Length] };
            m.RecomputeNormals();
            return m;
        }

        internal void RecomputeNormals()
        {
            Array.Clear(Normals);
            for (int i = 0; i < Indices.Length; i += 3)
            {
                int a = Indices[i], b = Indices[i + 1], c = Indices[i + 2];
                Vector3 n = Vector3.Cross(Positions[b] - Positions[a], Positions[c] - Positions[a]);
                Normals[a] += n; Normals[b] += n; Normals[c] += n;
            }
            for (int i = 0; i < Normals.Length; i++)
                Normals[i] = Normals[i].LengthSquared() > 1e-8f ? Vector3.Normalize(Normals[i]) : Vector3.UnitY;
        }
    }

    readonly struct StaticMeshInstance(MeshData mesh, Matrix4x4 world, uint[]? texture, int texSize, uint solidColor)
    {
        internal readonly MeshData Mesh = mesh;
        internal readonly Matrix4x4 World = world;
        internal readonly uint[]? Texture = texture;
        internal readonly int TexSize = texSize;
        internal readonly uint SolidColor = solidColor;
    }

    readonly struct RockCollider(float baseX, float y, float z, float rx, float ry, float rz)
    {
        internal readonly float BaseX = baseX;
        internal readonly float Y = y;
        internal readonly float Z = z;
        internal readonly float Rx = rx;
        internal readonly float Ry = ry;
        internal readonly float Rz = rz;
    }

    sealed class PlantBlade
    {
        internal required MeshData Mesh;
        internal required Vector3[] OrigPositions;
        internal Matrix4x4 World;
        internal float Height, Phase, SwayAmp;
        internal uint Color;
        internal int Variant;
        internal bool IsBroadLeaf;
        public float WakeBend;
    }

    sealed class BigKoiState
    {
        internal required MeshData BodyMesh, TailMesh, DorsalMesh, PecLMesh, PecRMesh;
        internal required Vector3[] BodyOrig, TailOrig, DorsalOrig, PecOrig;
        internal float BodyLen, BodyH, TailLen;
        internal Vector3 Pos, Vel, Dir, SmoothDir, FleeTarget, WanderTarget;
        internal Vector3? CursorReturnTarget;
        internal KoiBehavior State = KoiBehavior.Cruise;
        internal FoodPellet? FeedTarget, BlockedFeedTarget;
        internal float FeedStallTimer, BestMouthDistance = float.PositiveInfinity;
        internal Vector3 ProgressAnchor, EscapeDirection;
        internal float NoProgressTimer, EscapeTimer;
        internal Vector3 OrbitAnchor;
        internal float OrbitTurn, FeedCooldown, BreachRecoveryTimer, SideAvoidTimer, SideAvoidDirection;
        internal bool GoldTurnActive;
        internal float FleeEnergy, FleeBurstTimer, WanderTimer, GulpTimer, MouthOpen, EdgePauseTimer, EdgeTurnBoostTimer, EdgeCooldown, SurfaceRippleTimer;
        internal float WagPhase, WagAmp = 0.14f, Scale = 0f, TargetScale = 0f, YawRate, LastYaw, Yaw, Pitch, Roll, BubbleTimer, StardustTimer, SwimEffort, BodyBend;
        internal int Variant;
        internal int Gender;
        internal float PairSwimCooldown;
    }

    sealed class SmallKoiState
    {
        internal Vector3 Pos, Vel, Dir, SmoothDir;
        internal Vector3 ImitationHeading;
        internal float ImitationDelay, ImitationTime;
        internal float WagPhase, MaxSpeed, Scale;
        internal int Variant;
    }

    struct BubbleState
    {
        internal Vector3 Pos;
        internal float Radius, Vy, Vx, Vz, WobblePhase, WobbleFreq, WobbleAmp, Age, Life;
    }

    sealed class FoodPellet
    {
        internal Koi3DFeedingBatch? Batch;
        internal Vector3 Pos, Vel;
        internal bool InWater, Eaten, Floating;
        internal float SinkSpeed, WobblePhase, Radius, Age;
        internal int ColorVariant;
    }

    struct SurfaceRipple
    {
        internal float X, Z, Age, MaxAge, MaxScale, BaseOpacity;
    }

    struct PendingRipple
    {
        internal float X, Z, Delay, MaxScale, Opacity;
    }

    struct StardustParticle
    {
        public Vector3 Pos;
        public Vector3 Vel;
        public float Radius;
        public float Phase;
        public float Age;
        public float Life;
        public byte TintMode;
    }

    struct SplashDrop
    {
        internal Vector3 Pos, Vel;
        internal float Age;
    }
}
