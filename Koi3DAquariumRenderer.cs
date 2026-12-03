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
    internal bool TexturesReady => texturesReady;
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
        bigKoi = BuildBigKoi();
        bigKois.Add(bigKoi);

        miniBodyMesh = BuildKoiBodyMesh(0.44f, 0.135f, 0.112f, 12, 8);
        miniTailMesh = BuildVeilTailMesh(0.26f, 0.23f, 4, 4);
        miniDorsalMesh = BuildDorsalMesh(0.21f, 0.095f);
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
        {
            bigKois.RemoveRange(targetCount, bigKois.Count - targetCount);
            int validMask = targetCount >= 30 ? int.MaxValue : ((1 << targetCount) - 1);
            Interlocked.And(ref extraAwayFishMask, validMask);
            for (int i = targetCount; i < fishLaunches.Length; i++)
                fishLaunches[i].Ready = false;
            if (activeBreachFishIndex >= targetCount)
            {
                activeBreachFishIndex = -1;
                breachApproachActive = false;
                breachLaunchReady = false;
            }
            if (hungryFishIndex >= targetCount)
            {
                hungryFishIndex = Math.Max(0, targetCount - 1);
                hungryFishAway = false;
                breachApproachActive = false;
            }
        }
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
            if (disposed) return;
            BuildRockeryAndHardware();
            BuildWaterPlants();
            InitSmallFish();
            SeedInitialBubbles();
            UpdateCameraMatrix(0f, 0f, false, 0.016f);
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
            System.Collections.Generic.List<FishLandingRecord>? extraLandReqs = null;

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
                if (pendingFishLandings.Count > 0)
                {
                    extraLandReqs = new System.Collections.Generic.List<FishLandingRecord>(pendingFishLandings.Count);
                    while (pendingFishLandings.Count > 0) extraLandReqs.Add(pendingFishLandings.Dequeue());
                }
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
            if (extraLandReqs != null)
            {
                for (int li = 0; li < extraLandReqs.Count; li++)
                {
                    var lr = extraLandReqs[li];
                    ApplyFishBreachLanding(lr.FishIndex, lr.NormX, lr.DirX, lr.CursorTarget);
                }
            }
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
