#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media.Imaging;
using OffWorkWidget;
using Windows.Graphics.Imaging;

namespace OffWorkWidget.WinUI;

// Ultra-low-latency 100% offline single-WriteableBitmap 3D Planet Renderer (#25 蔚蓝地球 & #26 静谧月球)
// Matches 地球1.html / 地球2.html shader pipeline 1:1 (sRGB->Linear -> HDR lighting -> ACES -> sRGB):
// - Square 288x288 buffer (Stretch.Uniform) so the globe fills ~85% of widget height cleanly.
// - Full 360-degree quaternion rotation (drag-to-spin + inertia + window-drag rolling + click impulse)
//   powered by fast branchless minimax Atan2/Asin + precomputed lighting/Fresnel/halo LUT (<0.8ms/frame).
internal sealed class Planet3DRenderer : IDisposable
{
    internal const int RenderWidth = 384;
    internal const int RenderHeight = 216;
    internal const int UltraRenderWidth = 768;
    internal const int UltraRenderHeight = 432;

    static readonly float[] SrgbToLinear = BuildSrgbToLinear();
    static readonly float[] AcesToSrgb = BuildAcesToSrgb();
    const float AcesLutMax = 6.0f;
    const int AcesLutSize = 2048;

    static float[] BuildSrgbToLinear()
    {
        var t = new float[256];
        for (int i = 0; i < 256; i++)
            t[i] = MathF.Pow(i / 255f, 2.2f);
        return t;
    }

    static float[] BuildAcesToSrgb()
    {
        var t = new float[AcesLutSize];
        const float invGamma = 1f / 2.2f;
        for (int i = 0; i < AcesLutSize; i++)
        {
            float x = (i / (float)(AcesLutSize - 1)) * AcesLutMax;
            float aces = Math.Clamp((x * (2.51f * x + 0.03f)) / (x * (2.43f * x + 0.59f) + 0.14f), 0f, 1f);
            t[i] = MathF.Pow(aces, invGamma);
        }
        return t;
    }

    readonly bool isMoon;
    int renderWidth;
    int renderHeight;
    int uiBitmapWidth;
    int uiBitmapHeight;
    WriteableBitmap bitmap = null!;
    Stream pixelStream = null!;
    byte[] buffer = null!;   // Active worker render buffer (Premultiplied BGRA8)
    byte[] readyBuf = null!; // Latest completed frame awaiting UI upload
    byte[] uiBuf = null!;    // UI-owned upload buffer
    readonly object swapGate = new();
    int readyWidth, readyHeight;
    bool hasReadyFrame;
    int renderInFlight;
    bool clearAllBuffersAfterGeometry;
    int starClearCountdown;

    readonly object configGate = new();
    bool hasPendingConfig;
    EffectParameters pendingCfgParams;
    bool pendingCfgLight;
    int pendingCfgQuality;
    bool pendingCfgRealSolar;
    double pendingCfgLogicalW, pendingCfgLogicalH;
    long lastTextureRetryMs;
    static long cachedRestYawTickMs;
    static float cachedRestYaw;

    sealed class RgbTexture
    {
        public readonly int Width;
        public readonly int Height;
        public readonly int WidthMask;
        public readonly int ShiftX;
        public readonly byte[] Rgb;

        public RgbTexture(int width, int height, byte[] rgb)
        {
            Width = width;
            Height = height;
            WidthMask = width - 1;
            ShiftX = 16 - BitOpsLog2(width);
            Rgb = rgb;
        }
    }

    sealed class GrayTexture
    {
        public readonly int Width;
        public readonly int Height;
        public readonly int WidthMask;
        public readonly int ShiftX;
        public readonly byte[] Luma;

        public GrayTexture(int width, int height, byte[] luma)
        {
            Width = width;
            Height = height;
            WidthMask = width - 1;
            ShiftX = 16 - BitOpsLog2(width);
            Luma = luma;
        }
    }

    static int BitOpsLog2(int pow2)
    {
        int n = 0;
        while ((pow2 >>= 1) > 0) n++;
        return n;
    }

    static readonly object CacheLock = new();
    static volatile RgbTexture? cachedEarthDay2K;
    static volatile RgbTexture? cachedEarthDay4K;
    static volatile RgbTexture? cachedEarthLights;
    static volatile GrayTexture? cachedEarthSpec;
    static volatile GrayTexture? cachedEarthClouds1K;
    static volatile GrayTexture? cachedEarthClouds2K;
    static volatile GrayTexture? cachedMoon;
    static volatile bool earth2KLoading;
    static volatile bool earth4KLoading;
    static volatile bool moonLoading;
    static volatile int cacheGeneration;

    struct SpherePixel
    {
        public int BufferOffset;
        public float Nx, Ny, Nz; // View-space unit normal
        public float DayTerm;    // Earth: ndotl * 1.85 | Moon: earthshine ambient
        public float AmbTerm;    // Earth: ambient floor | Moon: shadowCut
        public float SpecTerm;   // Earth: precomputed ocean specular | Moon: unused
        public float NightStr;   // Earth: nightMask * 4.8 | Moon: unused
        public float CloudLight; // Earth: smoothstep(-0.18, 0.35, ndotl) | Moon: unused
        public float NightFill;  // Earth real-solar: cool sapphire moonlight fill
        public float DayMix;     // Earth real-solar: smoothstep(-0.16, 0.28, ndotl)
        public float RimR, RimG, RimB;
        public float HaloR, HaloG, HaloB, HaloA; // Outer halo behind AA edge pixels so r=1.0 has zero dark/white seam
        public float EdgeAlpha;  // 0..1 AA edge (or halo alpha when !Inside)
        public bool Inside;
    }

    struct StarDot
    {
        public int X, Y;
        public bool Big;
        public float Phase, TwinkleSpd;
    }

    SpherePixel[] lut = Array.Empty<SpherePixel>();
    int lutCount;
    StarDot[] stars = Array.Empty<StarDot>();

    bool lightTheme;
    int textureQuality; // 0 = 2K 标准 (default), 1 = 4K 超清
    bool realSolarSync; // true = 实时太阳昼夜同步 (Earth only)
    float curLx, curLy, curLz;
    float solarIdleSeconds;
    bool solarLightingDirty;
    Vector3 cachedSolarLocal;
    long lastSolarLocalTickMs;
    int configuredCount = -1;
    double configuredSize = -1;
    bool configuredLight;
    double configuredLogicalW = 236;
    double configuredLogicalH = 190;

    // Globe-style orientation: unlimited 360-degree horizontal yaw + clamped +/-35 deg pitch with gentle upright return
    float yaw;
    float pitch;
    readonly float restPitch;
    readonly float axialRoll;
    const float MaxPitchRad = 0.62f; // ~35.5 deg
    float velYaw;
    float velPitch;
    bool userSpinning;
    double cloudDrift;
    volatile bool disposed;

    internal WriteableBitmap Bitmap => bitmap;

    internal Planet3DRenderer(bool moon, EffectParameters parameters, bool light, int earthQuality, bool earthRealSolar, double logicalW, double logicalH)
    {
        isMoon = moon;
        lightTheme = light;
        textureQuality = Math.Clamp(earthQuality, 0, 1);
        realSolarSync = !moon && earthRealSolar;
        configuredLogicalW = Math.Max(64, logicalW);
        configuredLogicalH = Math.Max(64, logicalH);
        int initW = !moon && textureQuality == 1 ? UltraRenderWidth : RenderWidth;
        int initH = !moon && textureQuality == 1 ? UltraRenderHeight : RenderHeight;
        AllocateUiSurface(initW, initH);
        AllocateWorkerBuffers(initW, initH);

        // Match 地球2.html / nasa_webgl.html orientation; Real Solar Sync centers directly on local timezone longitude
        yaw = moon ? -1.55f : (realSolarSync ? GetLocalRestYaw() : -2.65f);
        restPitch = moon ? 0.10f : 0.24f;
        pitch = restPitch;
        axialRoll = moon ? -0.08f : -0.20f;
        solarIdleSeconds = 10f;
        solarLightingDirty = realSolarSync;

        RebuildGeometry(parameters);
        if (realSolarSync)
        {
            Quaternion q0 = Quaternion.Normalize(
                Quaternion.CreateFromAxisAngle(Vector3.UnitZ, axialRoll) *
                Quaternion.CreateFromAxisAngle(Vector3.UnitX, pitch) *
                Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw));
            Matrix4x4 m0 = Matrix4x4.CreateFromQuaternion(Quaternion.Conjugate(q0));
            Vector3 s0 = GetRealSolarLocalDir();
            UpdateSunLighting(
                s0.X * m0.M11 + s0.Y * m0.M12 + s0.Z * m0.M13,
                s0.X * m0.M21 + s0.Y * m0.M22 + s0.Z * m0.M23,
                s0.X * m0.M31 + s0.Y * m0.M32 + s0.Z * m0.M33);
            solarLightingDirty = false;
        }
        EnsureTexturesRequested();
    }

    static float GetLocalRestYaw()
    {
        long nowMs = Environment.TickCount64;
        if (cachedRestYawTickMs != 0 && nowMs - cachedRestYawTickMs < 15_000)
            return cachedRestYaw;
        double offsetHours = TimeZoneInfo.Local.GetUtcOffset(DateTime.Now).TotalHours;
        cachedRestYaw = -(float)(offsetHours * (Math.PI / 12.0));
        cachedRestYawTickMs = nowMs;
        return cachedRestYaw;
    }

    static float WrapAnglePi(float a)
    {
        const float twoPi = MathF.PI * 2f;
        a %= twoPi;
        if (a > MathF.PI) a -= twoPi;
        else if (a < -MathF.PI) a += twoPi;
        return a;
    }

    Vector3 GetRealSolarLocalDir()
    {
        long nowMs = Environment.TickCount64;
        if (lastSolarLocalTickMs != 0 && nowMs - lastSolarLocalTickMs < 15_000)
            return cachedSolarLocal;
        lastSolarLocalTickMs = nowMs;

        DateTime utc = DateTime.UtcNow;
        double utcHours = utc.Hour + utc.Minute / 60.0 + utc.Second / 3600.0;
        // At 12:00 UTC the subsolar point is at 0° longitude; moves 15° West per hour
        double sunLon = (12.0 - utcHours) * (Math.PI / 12.0);
        // Accurate seasonal solar declination (±23.44°)
        double sunLat = 23.44 * (Math.PI / 180.0) * Math.Sin(2.0 * Math.PI * (utc.DayOfYear - 81) / 365.0);
        float cosLat = (float)Math.Cos(sunLat);
        cachedSolarLocal = Vector3.Normalize(new Vector3(
            cosLat * (float)Math.Sin(sunLon),
            (float)Math.Sin(sunLat),
            cosLat * (float)Math.Cos(sunLon)));
        return cachedSolarLocal;
    }

    void GetClassicSunDir(out float lx, out float ly, out float lz)
    {
        lx = isMoon ? 0.88f : -0.62f;
        ly = isMoon ? 0.22f : 0.28f;
        lz = isMoon ? 0.42f : 0.73f;
        float lLen = MathF.Sqrt(lx * lx + ly * ly + lz * lz);
        lx /= lLen; ly /= lLen; lz /= lLen;
    }

    void AllocateUiSurface(int width, int height)
    {
        uiBitmapWidth = width;
        uiBitmapHeight = height;
        pixelStream?.Dispose();
        bitmap = new WriteableBitmap(width, height);
        pixelStream = bitmap.PixelBuffer.AsStream();
        uiBuf = new byte[width * height * 4];
    }

    void AllocateWorkerBuffers(int width, int height)
    {
        renderWidth = width;
        renderHeight = height;
        int len = width * height * 4;
        buffer = new byte[len];
        lock (swapGate)
        {
            readyBuf = new byte[len];
            readyWidth = width;
            readyHeight = height;
            hasReadyFrame = false;
        }
        clearAllBuffersAfterGeometry = true;
    }

    internal void UpdateConfig(EffectParameters parameters, bool light, int earthQuality, bool earthRealSolar, double logicalW, double logicalH)
    {
        int nextQuality = Math.Clamp(earthQuality, 0, 1);
        int targetW = !isMoon && nextQuality == 1 ? UltraRenderWidth : RenderWidth;
        int targetH = !isMoon && nextQuality == 1 ? UltraRenderHeight : RenderHeight;
        if (targetW != uiBitmapWidth || targetH != uiBitmapHeight)
        {
            AllocateUiSurface(targetW, targetH);
            lock (swapGate) hasReadyFrame = false;
        }
        lock (configGate)
        {
            pendingCfgParams = parameters;
            pendingCfgLight = light;
            pendingCfgQuality = nextQuality;
            pendingCfgRealSolar = !isMoon && earthRealSolar;
            pendingCfgLogicalW = Math.Max(64, logicalW);
            pendingCfgLogicalH = Math.Max(64, logicalH);
            hasPendingConfig = true;
        }
    }

    void ApplyPendingConfigOnWorker()
    {
        EffectParameters parameters;
        bool light;
        int nextQuality;
        bool nextSolar;
        double lw, lh;
        lock (configGate)
        {
            if (!hasPendingConfig) return;
            hasPendingConfig = false;
            parameters = pendingCfgParams;
            light = pendingCfgLight;
            nextQuality = pendingCfgQuality;
            nextSolar = pendingCfgRealSolar;
            lw = pendingCfgLogicalW;
            lh = pendingCfgLogicalH;
        }
        lightTheme = light;
        bool surfaceResized = false;
        if (nextQuality != textureQuality)
        {
            textureQuality = nextQuality;
            if (!isMoon && textureQuality == 0)
            {
                lock (CacheLock)
                {
                    cacheGeneration++;
                    cachedEarthDay4K = null;
                    cachedEarthClouds2K = null;
                }
            }
            int targetW = !isMoon && textureQuality == 1 ? UltraRenderWidth : RenderWidth;
            int targetH = !isMoon && textureQuality == 1 ? UltraRenderHeight : RenderHeight;
            if (targetW != renderWidth || targetH != renderHeight)
            {
                AllocateWorkerBuffers(targetW, targetH);
                surfaceResized = true;
            }
            EnsureTexturesRequested();
        }
        if (nextSolar != realSolarSync)
        {
            realSolarSync = nextSolar;
            lastSolarLocalTickMs = 0;
            solarIdleSeconds = 10f; // smoothly glide to local hemisphere when enabled
            solarLightingDirty = true;
            if (!realSolarSync)
            {
                GetClassicSunDir(out float lx, out float ly, out float lz);
                UpdateSunLighting(lx, ly, lz);
                solarLightingDirty = false;
            }
        }
        bool geomChanged = surfaceResized || parameters.Count != configuredCount ||
            Math.Abs(parameters.Size - configuredSize) > 0.001 ||
            Math.Abs(lw - configuredLogicalW) > 1.0 ||
            Math.Abs(lh - configuredLogicalH) > 1.0;
        if (geomChanged)
        {
            configuredLogicalW = lw;
            configuredLogicalH = lh;
            RebuildGeometry(parameters);
            clearAllBuffersAfterGeometry = true;
            if (realSolarSync) solarLightingDirty = true;
        }
        else if (light != configuredLight)
        {
            configuredLight = light;
            // Clear leftover star pixels across all triple-buffer slots when switching Dark -> Light
            if (light && stars.Length > 0) starClearCountdown = 3;
            UpdateSunLighting(curLx, curLy, curLz);
        }
    }

    internal void TryPresentOnUiThread()
    {
        if (disposed) return;
        bool present = false;
        lock (swapGate)
        {
            if (hasReadyFrame && readyWidth == uiBitmapWidth && readyHeight == uiBitmapHeight && readyBuf.Length == uiBuf.Length)
            {
                (uiBuf, readyBuf) = (readyBuf, uiBuf);
                hasReadyFrame = false;
                present = true;
            }
            else if (hasReadyFrame)
            {
                // Stale resolution frame from before 2K<->4K switch; discard safely.
                hasReadyFrame = false;
            }
        }
        if (!present) return;
        pixelStream.Position = 0;
        pixelStream.Write(uiBuf, 0, uiBuf.Length);
        bitmap.Invalidate();
    }

    long lastSpinSampleTick;
    double lastDragLightingAt;

    // Direct 360-degree interactive drag spin (Alt+Left drag or Middle drag)
    internal void BeginUserSpin()
    {
        userSpinning = true;
        solarIdleSeconds = 0f;
        velYaw = 0f;
        velPitch = 0f;
        lastSpinSampleTick = Stopwatch.GetTimestamp();
    }

    internal void ApplyUserSpinDelta(double dx, double dy)
    {
        long nowTick = Stopwatch.GetTimestamp();
        double dt = lastSpinSampleTick == 0 ? 0.016 : (nowTick - lastSpinSampleTick) / (double)Stopwatch.Frequency;
        lastSpinSampleTick = nowTick;
        float spinDt = (float)Math.Clamp(dt, 0.004, 0.05);
        float dYaw = (float)(dx * 0.0115);
        float dPitch = (float)(dy * 0.0095);
        ApplyGlobeRotation(dYaw, dPitch);
        // Normalize angular velocity by actual pointer interval so 125Hz and 1000Hz mice feel consistent.
        float alpha = 1f - MathF.Exp(-spinDt * 36f);
        float instYaw = Math.Clamp(dYaw / spinDt * 0.42f, -12f, 12f);
        float instPitch = Math.Clamp(dPitch / spinDt * 0.32f, -6f, 6f);
        velYaw = velYaw * (1f - alpha) + instYaw * alpha;
        velPitch = velPitch * (1f - alpha) + instPitch * alpha;
    }

    internal void EndUserSpin()
    {
        userSpinning = false;
        velYaw = Math.Clamp(velYaw, -9.5f, 9.5f);
        velPitch = Math.Clamp(velPitch, -4.5f, 4.5f);
    }

    // Rolling globe impulse when dragging the desktop widget itself (unlimited horizontal yaw + clamped gentle tilt)
    internal void ApplyWindowDragVelocity(double vx, double vy, double dt)
    {
        if (userSpinning) return;
        float targetYaw = Math.Clamp((float)(vx * 0.0055), -5.5f, 5.5f);
        float targetPitch = Math.Clamp((float)(vy * 0.0028), -2.5f, 2.5f);
        float blend = Math.Clamp((float)(dt * 12.0), 0.05f, 0.5f);
        velYaw += (targetYaw - velYaw) * blend;
        velPitch += (targetPitch - velPitch) * blend;
    }

    // Tactile impulse when clicking the globe
    internal void KickSpin(float yawBoost = 3.2f, float pitchBoost = 0.0f)
    {
        solarIdleSeconds = 0f;
        velYaw = Math.Clamp(velYaw + yawBoost, -9.5f, 9.5f);
        if (MathF.Abs(pitchBoost) > 1e-4f)
            velPitch = Math.Clamp(velPitch + pitchBoost, -3.5f, 3.5f);
    }

    void ApplyGlobeRotation(float yawRad, float pitchRad)
    {
        yaw += yawRad;
        if (yaw > MathF.PI * 2f) yaw -= MathF.PI * 2f;
        else if (yaw < -MathF.PI * 2f) yaw += MathF.PI * 2f;

        float nextPitch = pitch + pitchRad;
        if (nextPitch > MaxPitchRad) { nextPitch = MaxPitchRad; if (velPitch > 0f) velPitch = 0f; }
        else if (nextPitch < -MaxPitchRad) { nextPitch = -MaxPitchRad; if (velPitch < 0f) velPitch = 0f; }
        pitch = nextPitch;
    }

    void EnsureTexturesRequested()
    {
        string planetsDir = Path.Combine(AppContext.BaseDirectory, "assets", "planets");
        if (isMoon)
        {
            if (cachedMoon != null || moonLoading) return;
            int gen;
            lock (CacheLock)
            {
                if (cachedMoon != null || moonLoading) return;
                moonLoading = true;
                gen = cacheGeneration;
            }
            _ = Task.Run(async () =>
            {
                try
                {
                    var loaded = await LoadGrayTextureAsync(Path.Combine(planetsDir, "moon_1024.jpg"), 512, 256, multiplyAlpha: false).ConfigureAwait(false);
                    lock (CacheLock) { if (gen == cacheGeneration) cachedMoon = loaded; }
                }
                finally { moonLoading = false; }
            });
            return;
        }

        if (textureQuality == 1)
        {
            if (cachedEarthDay4K != null && cachedEarthClouds2K != null && cachedEarthLights != null && cachedEarthSpec != null)
                return;
            if (earth4KLoading) return;
            int gen;
            lock (CacheLock)
            {
                if (earth4KLoading) return;
                earth4KLoading = true;
                gen = cacheGeneration;
            }
            _ = Task.Run(async () =>
            {
                try
                {
                    var tDay = cachedEarthDay4K == null
                        ? LoadRgbTextureAsync(Path.Combine(planetsDir, "earth_atmos_4096.jpg"), 2048, 1024)
                        : Task.FromResult<RgbTexture?>(cachedEarthDay4K);
                    var tLights = cachedEarthLights == null
                        ? LoadRgbTextureAsync(Path.Combine(planetsDir, "earth_lights_2048.png"), 1024, 512)
                        : Task.FromResult<RgbTexture?>(cachedEarthLights);
                    var tSpec = cachedEarthSpec == null
                        ? LoadGrayTextureAsync(Path.Combine(planetsDir, "earth_specular_2048.jpg"), 512, 256, multiplyAlpha: false)
                        : Task.FromResult<GrayTexture?>(cachedEarthSpec);
                    var tClouds = cachedEarthClouds2K == null
                        ? LoadGrayTextureAsync(Path.Combine(planetsDir, "earth_clouds_2048.jpg"), 2048, 1024, multiplyAlpha: false)
                        : Task.FromResult<GrayTexture?>(cachedEarthClouds2K);
                    await Task.WhenAll(tDay, tLights, tSpec, tClouds).ConfigureAwait(false);
                    lock (CacheLock)
                    {
                        if (gen == cacheGeneration)
                        {
                            if (tDay.Result != null) cachedEarthDay4K = tDay.Result;
                            if (tLights.Result != null) cachedEarthLights = tLights.Result;
                            if (tSpec.Result != null) cachedEarthSpec = tSpec.Result;
                            if (tClouds.Result != null) cachedEarthClouds2K = tClouds.Result;
                        }
                    }

                    if (gen == cacheGeneration && cachedEarthDay4K == null && cachedEarthDay2K == null)
                    {
                        var fbDay = await LoadRgbTextureAsync(Path.Combine(planetsDir, "earth_atmos_2048.jpg"), 1024, 512).ConfigureAwait(false)
                            ?? await LoadRgbTextureAsync(Path.Combine(planetsDir, "earth_atmos_4096.jpg"), 1024, 512).ConfigureAwait(false);
                        lock (CacheLock) { if (gen == cacheGeneration) cachedEarthDay2K = fbDay; }
                    }
                    if (gen == cacheGeneration && cachedEarthClouds2K == null && cachedEarthClouds1K == null)
                    {
                        var fbClouds = await LoadGrayTextureAsync(Path.Combine(planetsDir, "earth_clouds_2048.jpg"), 1024, 512, multiplyAlpha: false).ConfigureAwait(false);
                        lock (CacheLock) { if (gen == cacheGeneration) cachedEarthClouds1K = fbClouds; }
                    }
                }
                finally { earth4KLoading = false; }
            });
        }
        else
        {
            if (cachedEarthDay2K != null && cachedEarthClouds1K != null && cachedEarthLights != null && cachedEarthSpec != null)
                return;
            if (earth2KLoading) return;
            int gen;
            lock (CacheLock)
            {
                if (earth2KLoading) return;
                earth2KLoading = true;
                gen = cacheGeneration;
            }
            _ = Task.Run(async () =>
            {
                try
                {
                    var tDay = cachedEarthDay2K == null
                        ? LoadRgbTextureWithFallbackAsync(
                            Path.Combine(planetsDir, "earth_atmos_2048.jpg"),
                            Path.Combine(planetsDir, "earth_atmos_4096.jpg"),
                            1024, 512)
                        : Task.FromResult<RgbTexture?>(cachedEarthDay2K);
                    var tLights = cachedEarthLights == null
                        ? LoadRgbTextureAsync(Path.Combine(planetsDir, "earth_lights_2048.png"), 1024, 512)
                        : Task.FromResult<RgbTexture?>(cachedEarthLights);
                    var tSpec = cachedEarthSpec == null
                        ? LoadGrayTextureAsync(Path.Combine(planetsDir, "earth_specular_2048.jpg"), 512, 256, multiplyAlpha: false)
                        : Task.FromResult<GrayTexture?>(cachedEarthSpec);
                    var tClouds = cachedEarthClouds1K == null
                        ? LoadGrayTextureAsync(Path.Combine(planetsDir, "earth_clouds_2048.jpg"), 1024, 512, multiplyAlpha: false)
                        : Task.FromResult<GrayTexture?>(cachedEarthClouds1K);
                    await Task.WhenAll(tDay, tLights, tSpec, tClouds).ConfigureAwait(false);
                    lock (CacheLock)
                    {
                        if (gen == cacheGeneration)
                        {
                            if (tDay.Result != null) cachedEarthDay2K = tDay.Result;
                            if (tLights.Result != null) cachedEarthLights = tLights.Result;
                            if (tSpec.Result != null) cachedEarthSpec = tSpec.Result;
                            if (tClouds.Result != null) cachedEarthClouds1K = tClouds.Result;
                        }
                    }
                }
                finally { earth2KLoading = false; }
            });
        }
    }

    static async Task<RgbTexture?> LoadRgbTextureWithFallbackAsync(string primaryPath, string fallbackPath, uint targetW, uint targetH)
        => await LoadRgbTextureAsync(primaryPath, targetW, targetH).ConfigureAwait(false)
           ?? await LoadRgbTextureAsync(fallbackPath, targetW, targetH).ConfigureAwait(false);

    static async Task<RgbTexture?> LoadRgbTextureAsync(string path, uint targetW, uint targetH)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var ras = fs.AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(ras).AsTask().ConfigureAwait(false);
            var transform = new BitmapTransform
            {
                ScaledWidth = targetW,
                ScaledHeight = targetH,
                InterpolationMode = BitmapInterpolationMode.Fant
            };
            var pixelProvider = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Rgba8,
                BitmapAlphaMode.Straight,
                transform,
                ExifOrientationMode.IgnoreExifOrientation,
                ColorManagementMode.DoNotColorManage).AsTask().ConfigureAwait(false);
            byte[] rgba = pixelProvider.DetachPixelData();
            int expected = checked((int)(targetW * targetH));
            int count = Math.Min(expected, rgba.Length / 4);
            byte[] rgb = new byte[expected * 3];
            for (int i = 0, j = 0; j < count * 3; i += 4, j += 3)
            {
                rgb[j] = rgba[i];
                rgb[j + 1] = rgba[i + 1];
                rgb[j + 2] = rgba[i + 2];
            }
            return new RgbTexture((int)targetW, (int)targetH, rgb);
        }
        catch
        {
            return null;
        }
    }

    static async Task<GrayTexture?> LoadGrayTextureAsync(string path, uint targetW, uint targetH, bool multiplyAlpha)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var ras = fs.AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(ras).AsTask().ConfigureAwait(false);
            var transform = new BitmapTransform
            {
                ScaledWidth = targetW,
                ScaledHeight = targetH,
                InterpolationMode = BitmapInterpolationMode.Fant
            };
            var pixelProvider = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Rgba8,
                BitmapAlphaMode.Straight,
                transform,
                ExifOrientationMode.IgnoreExifOrientation,
                ColorManagementMode.DoNotColorManage).AsTask().ConfigureAwait(false);
            byte[] rgba = pixelProvider.DetachPixelData();
            int expected = checked((int)(targetW * targetH));
            int count = Math.Min(expected, rgba.Length / 4);
            byte[] luma = new byte[expected];
            if (multiplyAlpha)
            {
                for (int i = 0, j = 0; j < count; i += 4, j++)
                    luma[j] = (byte)((rgba[i] * rgba[i + 3] + 127) / 255);
            }
            else
            {
                for (int i = 0, j = 0; j < count; i += 4, j++)
                    luma[j] = rgba[i];
            }
            return new GrayTexture((int)targetW, (int)targetH, luma);
        }
        catch
        {
            return null;
        }
    }

    void RebuildGeometry(EffectParameters parameters)
    {
        configuredCount = parameters.Count;
        configuredSize = parameters.Size;
        configuredLight = lightTheme;

        Array.Clear(buffer, 0, buffer.Length);

        bool wideMode = configuredLogicalW > configuredLogicalH * 1.42;
        double sz = Math.Clamp(parameters.Size, 0.5, 1.8);
        double rDip;
        float cx, cy;

        if (wideMode)
        {
            // Wide (pet) mode: stay anchored behind left countdown and strictly inside safe bounds so it never crowds the pet
            cx = renderWidth * 0.325f;
            cy = renderHeight * 0.5f;
            rDip = sz <= 1.0
                ? (38.0 + (sz - 0.5) * 60.0)   // 0.5x -> 38 DIP, 1.0x -> 68 DIP
                : (68.0 + (sz - 1.0) * 20.0);  // 1.8x -> 84 DIP (never invades right pet column)
        }
        else if (sz <= 1.0)
        {
            // Compact (no-pet) mode <= 1.0x: centered full globe with clean breathing margin
            cx = renderWidth * 0.5f;
            cy = renderHeight * 0.5f;
            rDip = 38.0 + (sz - 0.5) * 60.0;   // 1.0x -> 68 DIP (100% visible)
        }
        else
        {
            // Compact (no-pet) mode > 1.0x: smoothly zoom into orbital horizon arc while keeping top halo 100% intact
            float t = (float)((sz - 1.0) / 0.8); // 0..1
            rDip = 68.0 + t * 48.0;              // 1.0x -> 68 DIP, 1.8x -> 116 DIP
            double haloPad = isMoon ? 1.055 : 1.095;
            double cyDip = Math.Max(configuredLogicalH * 0.5, rDip * haloPad + 10.0);
            cx = renderWidth * (0.50f + t * 0.14f);
            cy = (float)(cyDip * (renderHeight / configuredLogicalH));
        }
        float radiusX = (float)(rDip * (renderWidth / configuredLogicalW));
        float radiusY = (float)(rDip * (renderHeight / configuredLogicalH));
        float haloRatio = isMoon ? 1.055f : 1.095f;
        float outerRX = radiusX * haloRatio;
        float outerRY = radiusY * haloRatio;
        float outerR = MathF.Max(outerRX, outerRY);
        float radiusMin = MathF.Min(radiusX, radiusY);

        int minX = Math.Max(0, (int)MathF.Floor(cx - outerRX - 1));
        int maxX = Math.Min(renderWidth - 1, (int)MathF.Ceiling(cx + outerRX + 1));
        int minY = Math.Max(0, (int)MathF.Floor(cy - outerRY - 1));
        int maxY = Math.Min(renderHeight - 1, (int)MathF.Ceiling(cy + outerRY + 1));

        int maxPixels = (maxX - minX + 1) * (maxY - minY + 1);
        if (lut.Length < maxPixels) lut = new SpherePixel[maxPixels];

        float invRX = 1.0f / radiusX;
        float invRY = 1.0f / radiusY;
        float haloSpan = haloRatio - 1.0f;
        int idx = 0;

        for (int y = minY; y <= maxY; y++)
        {
            float dy = (y + 0.5f - cy) * invRY;
            float dy2 = dy * dy;
            int rowOff = y * renderWidth * 4;
            for (int x = minX; x <= maxX; x++)
            {
                float dx = (x + 0.5f - cx) * invRX;
                float r2 = dx * dx + dy2;
                if (r2 > haloRatio * haloRatio) continue;

                float r = MathF.Sqrt(r2);
                if (r <= 1.0f)
                {
                    float nx = dx;
                    float ny = -dy;
                    float nz = MathF.Sqrt(MathF.Max(0f, 1.0f - r2));
                    float edge = SmoothStep(0f, 1.6f, (1.0f - r) * radiusMin);
                    lut[idx++] = new SpherePixel
                    {
                        BufferOffset = rowOff + x * 4,
                        Nx = nx, Ny = ny, Nz = nz,
                        HaloR = isMoon ? 0.84f : 0.30f,
                        HaloG = isMoon ? 0.86f : 0.72f,
                        HaloB = isMoon ? 0.90f : 1.00f,
                        EdgeAlpha = edge,
                        Inside = true
                    };
                }
                else
                {
                    float t = Math.Clamp((r - 1.0f) / haloSpan, 0f, 1f);
                    float falloff = MathF.Pow(1.0f - t, isMoon ? 4.5f : 4.2f);
                    if (falloff < 0.005f) continue;
                    float dirX = dx / r, dirY = -dy / r;
                    lut[idx++] = new SpherePixel
                    {
                        BufferOffset = rowOff + x * 4,
                        Nx = dirX, Ny = dirY, Nz = falloff,
                        RimR = isMoon ? 0.84f : 0.30f,
                        RimG = isMoon ? 0.86f : 0.72f,
                        RimB = isMoon ? 0.90f : 1.00f,
                        Inside = false
                    };
                }
            }
        }
        lutCount = idx;
        GetClassicSunDir(out float initLx, out float initLy, out float initLz);
        UpdateSunLighting(initLx, initLy, initLz);

        // Always pre-generate the 28 star positions once so Dark <-> Light flips during drag never reallocate or rebuild geometry
        stars = new StarDot[28];
        var rng = new Random(isMoon ? 26088 : 25042);
        float minStarDistSq = (outerR + 5f) * (outerR + 5f);
        for (int i = 0; i < stars.Length; i++)
        {
            int sx = 6 + rng.Next(renderWidth - 12);
            int sy = 6 + rng.Next(renderHeight - 12);
            float ddx = sx - cx, ddy = sy - cy;
            if (ddx * ddx + ddy * ddy < minStarDistSq) continue;
            stars[i] = new StarDot
            {
                X = sx, Y = sy,
                Big = rng.NextDouble() > 0.72,
                Phase = (float)(rng.NextDouble() * Math.PI * 2.0),
                TwinkleSpd = 1.4f + (float)rng.NextDouble() * 1.8f
            };
        }
    }

    void UpdateSunLighting(float lx, float ly, float lz)
    {
        curLx = lx; curLy = ly; curLz = lz;
        float hx = lx, hy = ly, hz = lz + 1.0f;
        float hLen = MathF.Sqrt(hx * hx + hy * hy + hz * hz);
        if (hLen > 1e-4f) { hx /= hLen; hy /= hLen; hz /= hLen; }
        else { hx = 0f; hy = 0f; hz = 1f; }

        // Soft cool-sapphire moonlight fill direction from nasa_webgl.html (normalize(0.45, 0.52, 0.72))
        const float mx = 0.4513f, my = 0.5215f, mz = 0.7221f;
        // Balanced midnight-sapphire night floor: rich deep navy on dark backgrounds (never dead #000000 black)
        float nightAmb = lightTheme ? 0.062f : 0.048f;
        float earthAmb = lightTheme ? 0.048f : 0.026f;
        float moonAmb = lightTheme ? 0.06f : 0.032f;
        float earthHaloInt = lightTheme ? 0.45f : 1.0f;
        float moonHaloInt = lightTheme ? 0.14f : 0.28f;
        float haloInt = isMoon ? moonHaloInt : earthHaloInt;
        float rimScale = lightTheme ? 0.72f : 1.0f;

        int count = lutCount;
        for (int i = 0; i < count; i++)
        {
            ref var p = ref lut[i];
            if (!p.Inside)
            {
                float sunDot = p.Nx * lx + p.Ny * ly;
                float sunSide = SmoothStep(-0.25f, 0.72f, sunDot);
                float a = p.Nz * (0.22f + 0.90f * sunSide) * haloInt;
                p.EdgeAlpha = a > 0.004f ? Math.Clamp(a, 0f, 1f) : 0f;
                continue;
            }

            float nx = p.Nx, ny = p.Ny, nz = p.Nz;
            float ndotl = nx * lx + ny * ly + nz * lz;

            if (p.EdgeAlpha < 0.999f)
            {
                float len2 = nx * nx + ny * ny;
                float invLen = len2 > 1e-6f ? (1f / MathF.Sqrt(len2)) : 1f;
                float sunDot = (nx * invLen) * lx + (ny * invLen) * ly;
                float sunSide = SmoothStep(-0.25f, 0.72f, sunDot);
                p.HaloA = Math.Clamp((0.22f + 0.90f * sunSide) * haloInt, 0f, 1f);
            }
            else p.HaloA = 0f;

            if (!isMoon)
            {
                float ndotlPos = Math.Clamp(ndotl, 0f, 1f);
                float dayTerm = SmoothStep(-0.10f, 0.26f, ndotl);
                float nightMask = 1.0f - SmoothStep(-0.20f, 0.10f, ndotl);
                float ndoth = Math.Clamp(nx * hx + ny * hy + nz * hz, 0f, 1f);
                float specTerm = MathF.Pow(ndoth, 42f) * dayTerm * 0.48f;
                float cloudLight = SmoothStep(-0.18f, 0.35f, ndotl);
                float fresnel = MathF.Pow(1.0f - nz, 4.2f);
                float sunRim = SmoothStep(-0.22f, 0.68f, ndotl);
                // Luminous ice-blue atmospheric limb even during full night (matching nasa_webgl.html)
                float rim = fresnel * (0.28f + sunRim * 1.35f) * rimScale;
                float moonDiff = Math.Clamp(nx * mx + ny * my + nz * mz, 0f, 1f);
                p.DayTerm = ndotlPos * 1.92f;
                p.AmbTerm = earthAmb;
                p.NightFill = nightAmb + moonDiff * 0.065f;
                p.DayMix = SmoothStep(-0.16f, 0.28f, ndotl);
                p.SpecTerm = specTerm;
                p.NightStr = nightMask * (lightTheme ? 4.4f : 4.6f);
                p.CloudLight = cloudLight;
                p.RimR = rim * 0.24f;
                p.RimG = rim * 0.68f;
                p.RimB = rim * 1.00f;
            }
            else
            {
                float shadowCut = SmoothStep(-0.08f, 0.18f, ndotl);
                float fresnel = MathF.Pow(1.0f - nz, 4.4f) * (0.04f + 0.22f * shadowCut);
                p.DayTerm = moonAmb;
                p.AmbTerm = shadowCut;
                p.RimR = fresnel * 0.80f;
                p.RimG = fresnel * 0.82f;
                p.RimB = fresnel * 0.86f;
            }
        }
    }

    internal void StepAndRender(double now, double dt, double speed, double opacity, bool isDragging = false, bool allowPresent = true)
    {
        if (disposed) return;

        // 1. Present latest completed background frame onto WriteableBitmap (<0.1ms on UI thread)
        if (allowPresent) TryPresentOnUiThread();

        // 2. Advance rotation & cloud drift cleanly on UI thread so drag-spin & inertia remain 0-latency
        bool solarActive = !isMoon && (hasPendingConfig ? pendingCfgRealSolar : realSolarSync);
        if (!userSpinning)
        {
            // Silky exponential inertia damping (exact 地球2.html: pow(0.06, dt))
            float fdt = (float)dt;
            float damp = MathF.Pow(0.06f, fdt);
            velYaw *= damp;
            velPitch *= damp;
            if (MathF.Abs(velYaw) < 0.001f) velYaw = 0f;
            if (MathF.Abs(velPitch) < 0.001f) velPitch = 0f;

            if (solarActive)
            {
                ApplyGlobeRotation(velYaw * fdt, velPitch * fdt);
                if (MathF.Abs(velYaw) < 0.18f && MathF.Abs(velPitch) < 0.18f)
                {
                    solarIdleSeconds += fdt;
                    // Smoothly restore back to the real-time local hemisphere ~1.8s after user finishes spinning
                    if (solarIdleSeconds > 1.8f)
                    {
                        float targetYaw = GetLocalRestYaw();
                        float yawErr = WrapAnglePi(targetYaw - yaw);
                        float ease = 1f - MathF.Exp(-3.2f * fdt);
                        if (MathF.Abs(yawErr) > 0.0006f)
                            yaw = WrapAnglePi(yaw + yawErr * ease);
                        else
                            yaw = targetYaw;
                        if (MathF.Abs(pitch - restPitch) > 0.0006f)
                            pitch += (restPitch - pitch) * ease;
                        else
                            pitch = restPitch;
                    }
                }
                else solarIdleSeconds = 0f;
            }
            else
            {
                float autoYaw = (float)(dt * (isMoon ? 0.12 : 0.16) * speed);
                ApplyGlobeRotation(autoYaw + velYaw * fdt, velPitch * fdt);
            }

            // Gently ease pitch back toward classic upright axial tilt once vertical inertia settles
            if (MathF.Abs(velPitch) < 0.12f && MathF.Abs(pitch - restPitch) > 0.0005f)
                pitch += (restPitch - pitch) * (1f - MathF.Exp(-1.6f * fdt));
        }

        cloudDrift += dt * (solarActive ? 0.0075 : 0.0045) * speed;
        if (cloudDrift >= 1.0) cloudDrift -= 1.0;

        // Retry texture load if a prior load was invalidated by rapid effect switching (ReleaseUnusedCache race)
        bool needsTextures = isMoon
            ? (cachedMoon == null && !moonLoading)
            : (textureQuality == 1
                ? (cachedEarthDay4K == null && !earth4KLoading)
                : (cachedEarthDay2K == null && !earth2KLoading));
        if (needsTextures)
        {
            long tickNow = Environment.TickCount64;
            if (tickNow - lastTextureRetryMs >= 1000)
            {
                lastTextureRetryMs = tickNow;
                EnsureTexturesRequested();
            }
        }

        // 3. Kick off asynchronous background rasterization if worker is idle (zero UI-thread stalls!)
        if (Interlocked.CompareExchange(ref renderInFlight, 1, 0) != 0)
            return;

        Quaternion orientation = Quaternion.Normalize(
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, axialRoll) *
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, pitch) *
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw));
        Matrix4x4 mat = Matrix4x4.CreateFromQuaternion(Quaternion.Conjugate(orientation));
        double snapCloudDrift = cloudDrift;
        double snapNow = now;
        double snapOpacity = opacity;
        bool snapDragging = isDragging;

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                if (disposed) return;
                RenderFrameWorker(snapNow, mat, snapCloudDrift, snapOpacity, snapDragging);
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref renderInFlight, 0);
            }
        });
    }

    void RenderFrameWorker(double now, Matrix4x4 mat, double snapCloudDrift, double opacity, bool isDragging)
    {
        if (disposed) return;
        ApplyPendingConfigOnWorker();

        if (clearAllBuffersAfterGeometry)
        {
            clearAllBuffersAfterGeometry = false;
            Array.Clear(buffer, 0, buffer.Length);
            starClearCountdown = 3;
        }
        else if (starClearCountdown > 0)
        {
            Array.Clear(buffer, 0, buffer.Length);
            starClearCountdown--;
        }

        // Real Solar Day/Night Sync: transform UTC subsolar direction from planet-local -> view-space via mat^T
        if (!isMoon && realSolarSync)
        {
            Vector3 sLoc = GetRealSolarLocalDir();
            float lx = sLoc.X * mat.M11 + sLoc.Y * mat.M12 + sLoc.Z * mat.M13;
            float ly = sLoc.X * mat.M21 + sLoc.Y * mat.M22 + sLoc.Z * mat.M23;
            float lz = sLoc.X * mat.M31 + sLoc.Y * mat.M32 + sLoc.Z * mat.M33;
            float diff = MathF.Abs(lx - curLx) + MathF.Abs(ly - curLy) + MathF.Abs(lz - curLz);
            bool shouldUpdateLighting = solarLightingDirty ||
                (!isDragging && diff > 0.0025f) ||
                (isDragging && diff > 0.14f && now - lastDragLightingAt >= 0.12);
            if (shouldUpdateLighting)
            {
                UpdateSunLighting(lx, ly, lz);
                solarLightingDirty = false;
                if (isDragging) lastDragLightingAt = now;
            }
        }

        float op = (float)Math.Clamp(opacity, 0.05, 1.0) * (lightTheme ? 0.94f : 1.0f);
        if (!lightTheme && stars.Length > 0) DrawStars((float)now, op);

        if (isMoon)
            RenderMoonFast(op, mat.M11, mat.M12, mat.M13, mat.M21, mat.M22, mat.M23, mat.M31, mat.M32, mat.M33);
        else
            RenderEarthFast(op, snapCloudDrift, mat.M11, mat.M12, mat.M13, mat.M21, mat.M22, mat.M23, mat.M31, mat.M32, mat.M33);

        if (disposed) return;
        lock (swapGate)
        {
            if (readyBuf.Length == buffer.Length)
            {
                (buffer, readyBuf) = (readyBuf, buffer);
                readyWidth = renderWidth;
                readyHeight = renderHeight;
                hasReadyFrame = true;
            }
        }
    }

    void ClearStars()
    {
        for (int i = 0; i < stars.Length; i++)
        {
            ref readonly var s = ref stars[i];
            if (s.X == 0 && s.Y == 0) continue;
            int off = (s.Y * renderWidth + s.X) * 4;
            WritePremul(off, 0, 0, 0, 0);
            if (s.Big)
            {
                WritePremul(off - 4, 0, 0, 0, 0);
                WritePremul(off + 4, 0, 0, 0, 0);
                WritePremul(off - renderWidth * 4, 0, 0, 0, 0);
                WritePremul(off + renderWidth * 4, 0, 0, 0, 0);
            }
        }
    }

    void DrawStars(float now, float op)
    {
        for (int i = 0; i < stars.Length; i++)
        {
            ref readonly var s = ref stars[i];
            if (s.X == 0 && s.Y == 0) continue;
            float tw = 0.48f + 0.52f * MathF.Sin(now * s.TwinkleSpd + s.Phase);
            float a = tw * 0.72f * op;
            int off = (s.Y * renderWidth + s.X) * 4;
            WritePremul(off, 0.90f * a, 0.96f * a, a, a);
            if (s.Big)
            {
                float arm = a * 0.45f;
                WritePremul(off - 4, 0.88f * arm, 0.94f * arm, arm, arm);
                WritePremul(off + 4, 0.88f * arm, 0.94f * arm, arm, arm);
                WritePremul(off - renderWidth * 4, 0.88f * arm, 0.94f * arm, arm, arm);
                WritePremul(off + renderWidth * 4, 0.88f * arm, 0.94f * arm, arm, arm);
            }
        }
    }

    // Fast minimax Atan2 -> [0, 1) equirectangular U (sub-pixel accuracy, ~5x faster than MathF.Atan2)
    static float FastAtan2Norm(float y, float x)
    {
        float ax = x < 0f ? -x : x;
        float ay = y < 0f ? -y : y;
        float mx = ax > ay ? ax : ay;
        float mn = ax < ay ? ax : ay;
        float a = mn / (mx + 1e-7f);
        float s = a * a;
        float r = ((-0.0464964749f * s + 0.15931422f) * s - 0.327622764f) * s * a + a;
        if (ay > ax) r = 1.57079637f - r;
        if (x < 0f) r = 3.14159274f - r;
        if (y < 0f) r = -r;
        return r * (1f / (MathF.PI * 2f)) + 0.5f;
    }

    // Fast minimax Asin -> [0, 1] equirectangular V
    static float FastAsinNorm(float y)
    {
        float neg = y < 0f ? 1f : 0f;
        float ay = y < 0f ? -y : y;
        if (ay > 1f) ay = 1f;
        float res = -0.0187293f;
        res = res * ay + 0.0742610f;
        res = res * ay - 0.2121144f;
        res = res * ay + 1.5707288f;
        res = 1.57079637f - MathF.Sqrt(1f - ay) * res;
        float asinVal = neg > 0f ? -res : res;
        return 0.5f - asinVal * (1f / MathF.PI);
    }

    static float ToneMapSrgb(float linear)
    {
        if (linear <= 0f) return 0f;
        int idx = (int)(linear * ((AcesLutSize - 1) / AcesLutMax));
        if (idx >= AcesLutSize) idx = AcesLutSize - 1;
        return AcesToSrgb[idx];
    }

    unsafe void RenderEarthFast(float op, double snapCloudDrift, float m11, float m12, float m13, float m21, float m22, float m23, float m31, float m32, float m33)
    {
        bool hiRes = textureQuality == 1;
        RgbTexture? dayTex = hiRes ? (cachedEarthDay4K ?? cachedEarthDay2K) : (cachedEarthDay2K ?? cachedEarthDay4K);
        GrayTexture? cloudsTex = hiRes ? (cachedEarthClouds2K ?? cachedEarthClouds1K) : (cachedEarthClouds1K ?? cachedEarthClouds2K);
        RgbTexture? lightsTex = cachedEarthLights;
        GrayTexture? specTex = cachedEarthSpec;

        int cloudOff16 = (int)(snapCloudDrift * 65536.0) & 65535;
        const float inv255 = 1f / 255f;
        float[] s2l = SrgbToLinear;

        fixed (byte* dst = buffer)
        fixed (SpherePixel* lutPtr = lut)
        {
            byte[]? dayArr = dayTex?.Rgb;
            byte[]? lightArr = lightsTex?.Rgb;
            byte[]? specArr = specTex?.Luma;
            byte[]? cloudArr = cloudsTex?.Luma;

            int dayW = dayTex?.Width ?? 0, dayH = dayTex?.Height ?? 0, dayWMask = dayTex?.WidthMask ?? 0, dayShift = dayTex?.ShiftX ?? 0;
            int lightW = lightsTex?.Width ?? 0, lightH = lightsTex?.Height ?? 0, lightWMask = lightsTex?.WidthMask ?? 0, lightShift = lightsTex?.ShiftX ?? 0;
            int specW = specTex?.Width ?? 0, specH = specTex?.Height ?? 0, specWMask = specTex?.WidthMask ?? 0, specShift = specTex?.ShiftX ?? 0;
            int cldW = cloudsTex?.Width ?? 0, cldH = cloudsTex?.Height ?? 0, cldWMask = cloudsTex?.WidthMask ?? 0, cldShift = cloudsTex?.ShiftX ?? 0;

            int count = lutCount;
            IntPtr dstAddr = (IntPtr)dst;
            IntPtr lutAddr = (IntPtr)lutPtr;
            void RenderRange(int start, int end)
            {
                byte* dstP = (byte*)dstAddr;
                SpherePixel* lutP = (SpherePixel*)lutAddr;
                for (int i = start; i < end; i++)
                {
                    SpherePixel* p = lutP + i;
                    int off = p->BufferOffset;

                    if (!p->Inside)
                    {
                        float a = p->EdgeAlpha * op;
                        dstP[off] = (byte)(p->RimB * a * 255f + 0.5f);
                        dstP[off + 1] = (byte)(p->RimG * a * 255f + 0.5f);
                        dstP[off + 2] = (byte)(p->RimR * a * 255f + 0.5f);
                        dstP[off + 3] = (byte)(a * 255f + 0.5f);
                        continue;
                    }

                // Transform view-space normal into planet local space via 3x3 matrix
                float nx = p->Nx, ny = p->Ny, nz = p->Nz;
                float px = nx * m11 + ny * m21 + nz * m31;
                float py = nx * m12 + ny * m22 + nz * m32;
                float pz = nx * m13 + ny * m23 + nz * m33;

                int u16 = (int)(FastAtan2Norm(px, pz) * 65536f) & 65535;
                int v16 = (int)(FastAsinNorm(py) * 65535f);
                if (v16 < 0) v16 = 0; else if (v16 > 65535) v16 = 65535;

                float dr, dg, db, specVal, nightR, nightG, nightB, cloudVal;

                if (dayArr != null)
                {
                    if (hiRes)
                    {
                        int fx = (u16 * dayW) >> 8;
                        int fy = (v16 * (dayH - 1)) >> 8;
                        int x0 = (fx >> 8) & dayWMask;
                        int x1 = (x0 + 1) & dayWMask;
                        int y0 = fy >> 8;
                        int y1 = y0 + 1 < dayH ? y0 + 1 : y0;
                        float tx = (fx & 255) * inv255;
                        float ty = (fy & 255) * inv255;
                        float w00 = (1f - tx) * (1f - ty);
                        float w10 = tx * (1f - ty);
                        float w01 = (1f - tx) * ty;
                        float w11 = tx * ty;
                        int r0 = y0 * dayW, r1 = y1 * dayW;
                        int i00 = (r0 + x0) * 3, i10 = (r0 + x1) * 3;
                        int i01 = (r1 + x0) * 3, i11 = (r1 + x1) * 3;
                        dr = s2l[dayArr[i00]] * w00 + s2l[dayArr[i10]] * w10 + s2l[dayArr[i01]] * w01 + s2l[dayArr[i11]] * w11;
                        dg = s2l[dayArr[i00 + 1]] * w00 + s2l[dayArr[i10 + 1]] * w10 + s2l[dayArr[i01 + 1]] * w01 + s2l[dayArr[i11 + 1]] * w11;
                        db = s2l[dayArr[i00 + 2]] * w00 + s2l[dayArr[i10 + 2]] * w10 + s2l[dayArr[i01 + 2]] * w01 + s2l[dayArr[i11 + 2]] * w11;
                    }
                    else
                    {
                        int x = (u16 >> dayShift) & dayWMask;
                        int y = (v16 * dayH) >> 16;
                        int di = (y * dayW + x) * 3;
                        dr = s2l[dayArr[di]];
                        dg = s2l[dayArr[di + 1]];
                        db = s2l[dayArr[di + 2]];
                    }

                    if (specArr != null && p->SpecTerm > 0.002f)
                    {
                        int sx = (u16 >> specShift) & specWMask;
                        int sy = (v16 * specH) >> 16;
                        specVal = specArr[sy * specW + sx] * inv255;
                    }
                    else specVal = 0f;

                    if (lightArr != null && p->NightStr > 0.01f)
                    {
                        int lx = (u16 >> lightShift) & lightWMask;
                        int ly = (v16 * lightH) >> 16;
                        int li = (ly * lightW + lx) * 3;
                        nightR = s2l[lightArr[li]];
                        nightG = s2l[lightArr[li + 1]];
                        nightB = s2l[lightArr[li + 2]];
                    }
                    else { nightR = nightG = nightB = 0f; }

                    if (cloudArr != null)
                    {
                        int cu16 = (u16 - cloudOff16) & 65535;
                        int cx = (cu16 >> cldShift) & cldWMask;
                        int cy = (v16 * cldH) >> 16;
                        cloudVal = cloudArr[cy * cldW + cx] * inv255;
                    }
                    else cloudVal = 0f;
                }
                else
                {
                    ProceduralEarthSample(u16 * (1f / 65536f), v16 * (1f / 65536f), (float)snapCloudDrift,
                        out dr, out dg, out db, out specVal, out nightR, out cloudVal);
                    nightG = nightR * 0.72f;
                    nightB = nightR * 0.35f;
                }

                float cldShadow = cloudVal * 0.45f;
                float spec = specVal * p->SpecTerm * (1.0f - cldShadow);
                float r, g, b;
                if (realSolarSync)
                {
                    // Soft-compressed midnight cosmic-blue night fill:
                    // keeps dark oceans velvety navy (no dead black void) and softens bright snow/Greenland patches.
                    float dm = p->DayMix;
                    float invDm = 1.0f - dm;
                    float nf = p->NightFill;
                    float dLit = p->DayTerm * (1.0f - cldShadow);
                    float nightLuma = dr * 0.25f + dg * 0.55f + db * 0.20f;
                    float softNight = 0.16f + 0.54f * MathF.Sqrt(Math.Clamp(nightLuma, 0f, 1f));
                    float nightBase = nf * invDm * softNight;
                    r = nightBase * 0.24f + dr * dLit * dm + 0.78f * spec;
                    g = nightBase * 0.52f + dg * dLit * dm + 0.90f * spec;
                    b = nightBase * 1.08f + db * dLit * dm + 1.00f * spec;
                }
                else
                {
                    float lit = p->DayTerm * (1.0f - cldShadow) + p->AmbTerm;
                    r = dr * lit + 0.75f * spec;
                    g = dg * lit + 0.88f * spec;
                    b = db * lit + 1.00f * spec;
                }

                if (p->NightStr > 0.01f)
                {
                    // Suppress faint dark-gray texture noise floor so unlit ocean/land stays pure deep navy
                    float nr = nightR > 0.0035f ? nightR - 0.0035f : 0f;
                    float ng = nightG > 0.0035f ? nightG - 0.0035f : 0f;
                    float nb = nightB > 0.0035f ? nightB - 0.0035f : 0f;
                    if (nr > 0f || ng > 0f || nb > 0f)
                    {
                        // Moving clouds gently veil & reveal city lights as they drift across the night hemisphere
                        float cMask = p->NightStr * (1.0f - cloudVal * 0.62f);
                        r += nr * 1.60f * cMask;
                        g += ng * 1.08f * cMask;
                        b += nb * 0.46f * cMask;
                    }
                }

                if (cloudVal > 0.02f)
                {
                    float cl = p->CloudLight;
                    float ca = cloudVal * (0.20f + 0.80f * cl);
                    if (ca > 0.92f) ca = 0.92f;
                    float invCa = 1f - ca;
                    // Delicate cool-sapphire moonlight sheen on drifting night clouds (R < G < B, zero gray washout)
                    float cr = 0.018f + (0.92f - 0.018f) * cl;
                    float cg = 0.036f + (0.96f - 0.036f) * cl;
                    float cb = 0.072f + (1.00f - 0.072f) * cl;
                    r = r * invCa + cr * ca;
                    g = g * invCa + cg * ca;
                    b = b * invCa + cb * ca;
                }

                r += p->RimR;
                g += p->RimG;
                b += p->RimB;

                float sr = ToneMapSrgb(r);
                float sg = ToneMapSrgb(g);
                float sb = ToneMapSrgb(b);

                float edge = p->EdgeAlpha;
                float outR, outG, outB, outA;
                if (edge >= 0.999f)
                {
                    outA = op;
                    outR = sr * op;
                    outG = sg * op;
                    outB = sb * op;
                }
                else
                {
                    // Seamless Porter-Duff source-over: anti-aliased planet edge over outer atmosphere halo
                    float sa = edge * op;
                    float ha = p->HaloA * op * (1f - edge);
                    outA = sa + ha;
                    outR = sr * sa + p->HaloR * ha;
                    outG = sg * sa + p->HaloG * ha;
                    outB = sb * sa + p->HaloB * ha;
                }
                int bb = (int)(outB * 255f + 0.5f); if (bb > 255) bb = 255;
                int gg = (int)(outG * 255f + 0.5f); if (gg > 255) gg = 255;
                int rr = (int)(outR * 255f + 0.5f); if (rr > 255) rr = 255;
                int aa = (int)(outA * 255f + 0.5f); if (aa > 255) aa = 255;

                dstP[off] = (byte)bb;
                dstP[off + 1] = (byte)gg;
                dstP[off + 2] = (byte)rr;
                dstP[off + 3] = (byte)aa;
                }
            }

            if (count >= 32000 && Environment.ProcessorCount >= 4)
            {
                int chunks = Math.Min(8, Environment.ProcessorCount);
                int chunkSize = (count + chunks - 1) / chunks;
                Parallel.For(0, chunks, c =>
                {
                    int s = c * chunkSize;
                    int e = Math.Min(count, s + chunkSize);
                    if (s < e) RenderRange(s, e);
                });
            }
            else
            {
                RenderRange(0, count);
            }
        }
    }

    unsafe void RenderMoonFast(float op, float m11, float m12, float m13, float m21, float m22, float m23, float m31, float m32, float m33)
    {
        GrayTexture? moonTex = cachedMoon;
        const float inv255 = 1f / 255f;
        const float lx = 0.8805f, ly = 0.2201f, lz = 0.4202f;
        float[] s2l = SrgbToLinear;

        fixed (byte* dst = buffer)
        fixed (SpherePixel* lutPtr = lut)
        {
            byte[]? mArr = moonTex?.Luma;
            int mw = moonTex?.Width ?? 0, mh = moonTex?.Height ?? 0, mWMask = moonTex?.WidthMask ?? 0;
            int mhMax = mh - 1;

            int count = lutCount;
            for (int i = 0; i < count; i++)
            {
                SpherePixel* p = lutPtr + i;
                int off = p->BufferOffset;

                if (!p->Inside)
                {
                    float a = p->EdgeAlpha * op;
                    dst[off] = (byte)(p->RimB * a * 255f + 0.5f);
                    dst[off + 1] = (byte)(p->RimG * a * 255f + 0.5f);
                    dst[off + 2] = (byte)(p->RimR * a * 255f + 0.5f);
                    dst[off + 3] = (byte)(a * 255f + 0.5f);
                    continue;
                }

                float nx = p->Nx, ny = p->Ny, nz = p->Nz;
                float px = nx * m11 + ny * m21 + nz * m31;
                float py = nx * m12 + ny * m22 + nz * m32;
                float pz = nx * m13 + ny * m23 + nz * m33;

                int u16 = (int)(FastAtan2Norm(px, pz) * 65536f) & 65535;
                int v16 = (int)(FastAsinNorm(py) * 65535f);
                if (v16 < 0) v16 = 0; else if (v16 > 65535) v16 = 65535;

                float albLin, dU, dV;
                if (mArr != null)
                {
                    // Smooth 4-tap bilinear sampling on WIC-prefiltered 512x256 lunar mosaic (zero pixel grain/aliasing)
                    int fx = (u16 * mw) >> 8;
                    int fy = (v16 * mhMax) >> 8;
                    int x0 = (fx >> 8) & mWMask;
                    int x1 = (x0 + 1) & mWMask;
                    int y0 = fy >> 8;
                    int y1 = y0 < mhMax ? y0 + 1 : mhMax;
                    float tx = (fx & 255) * inv255;
                    float ty = (fy & 255) * inv255;
                    int r0 = y0 * mw, r1 = y1 * mw;

                    float c00 = mArr[r0 + x0] * inv255;
                    float c10 = mArr[r0 + x1] * inv255;
                    float c01 = mArr[r1 + x0] * inv255;
                    float c11 = mArr[r1 + x1] * inv255;

                    float top = c00 + (c10 - c00) * tx;
                    float bot = c01 + (c11 - c01) * tx;
                    float c = top + (bot - top) * ty;

                    // Gentle crater relief gradient from bilinear neighbors (smooth, zero salt-and-pepper noise)
                    int xL = (x0 - 1) & mWMask;
                    int xR = (x1 + 1) & mWMask;
                    int yU = y0 > 0 ? y0 - 1 : 0;
                    int yD = y1 < mhMax ? y1 + 1 : mhMax;
                    float uL = mArr[r0 + xL] * inv255;
                    float uR = mArr[r0 + xR] * inv255;
                    float vU = mArr[yU * mw + x0] * inv255;
                    float vD = mArr[yD * mw + x0] * inv255;

                    float avg = (uL + uR + vU + vD) * 0.25f;
                    float sharp = c + (c - avg) * 0.22f;
                    if (sharp < 0.02f) sharp = 0.02f; else if (sharp > 1f) sharp = 1f;
                    albLin = s2l[(int)(sharp * 255f)];
                    dU = (uR - uL) * 0.65f;
                    dV = (vD - vU) * 0.65f;
                }
                else
                {
                    ProceduralMoonSample(u16 * (1f / 65536f), v16 * (1f / 65536f), out float srgbAlb, out dU, out dV);
                    albLin = srgbAlb * srgbAlb;
                }

                float bnx = nx - dU * 0.20f;
                float bny = ny + dV * 0.20f;
                float bnz = nz;
                float ndotl = bnx * lx + bny * ly + bnz * lz;
                if (ndotl < 0f) ndotl = 0f; else if (ndotl > 1f) ndotl = 1f;

                float lommel = ndotl / (ndotl + (bnz > 0.10f ? bnz : 0.10f) + 0.18f);
                float shade = p->DayTerm + (lommel * 1.05f + ndotl * 0.24f) * p->AmbTerm;

                float lum = albLin * shade;
                float sr = ToneMapSrgb(lum + p->RimR);
                float sg = ToneMapSrgb(lum + p->RimG);
                float sb = ToneMapSrgb(lum + p->RimB);

                float edge = p->EdgeAlpha;
                float outR, outG, outB, outA;
                if (edge >= 0.999f)
                {
                    outA = op;
                    outR = sr * op;
                    outG = sg * op;
                    outB = sb * op;
                }
                else
                {
                    // Seamless Porter-Duff source-over: anti-aliased planet edge over outer atmosphere halo
                    float sa = edge * op;
                    float ha = p->HaloA * op * (1f - edge);
                    outA = sa + ha;
                    outR = sr * sa + p->HaloR * ha;
                    outG = sg * sa + p->HaloG * ha;
                    outB = sb * sa + p->HaloB * ha;
                }
                int bb = (int)(outB * 255f + 0.5f); if (bb > 255) bb = 255;
                int gg = (int)(outG * 255f + 0.5f); if (gg > 255) gg = 255;
                int rr = (int)(outR * 255f + 0.5f); if (rr > 255) rr = 255;
                int aa = (int)(outA * 255f + 0.5f); if (aa > 255) aa = 255;

                dst[off] = (byte)bb;
                dst[off + 1] = (byte)gg;
                dst[off + 2] = (byte)rr;
                dst[off + 3] = (byte)aa;
            }
        }
    }

    static void ProceduralEarthSample(float u, float v, float cloudShift, out float r, out float g, out float b, out float spec, out float city, out float cloud)
    {
        float lon = u * MathF.PI * 2f;
        float lat = (v - 0.5f) * MathF.PI;
        float n = MathF.Sin(lon * 2.0f + 0.6f) * MathF.Cos(lat * 2.1f) * 0.52f
                + MathF.Sin(lon * 5.0f - lat * 3.0f) * 0.28f
                + MathF.Cos(lon * 9.0f + lat * 6.0f) * 0.14f;
        float pole = MathF.Abs(v - 0.5f) * 2f;
        if (pole > 0.84f)
        {
            r = 0.72f; g = 0.78f; b = 0.88f; spec = 0.1f; city = 0f;
        }
        else if (n > 0.12f)
        {
            float arid = Math.Clamp(MathF.Sin(lat * 4.5f) * 0.5f + 0.5f, 0f, 1f);
            r = 0.04f + arid * 0.14f; g = 0.12f + arid * 0.06f; b = 0.03f + arid * 0.02f;
            spec = 0.04f;
            city = (n > 0.16f && n < 0.38f && pole < 0.65f) ? MathF.Pow(MathF.Max(0f, MathF.Sin(lon * 24f) * MathF.Cos(lat * 22f)), 4f) * 0.55f : 0f;
        }
        else
        {
            r = 0.008f; g = 0.038f; b = 0.14f; spec = 0.88f; city = 0f;
        }
        float cl = MathF.Sin((u - cloudShift) * 14f + MathF.Sin(lat * 5f)) * MathF.Cos(lat * 6f);
        cloud = Math.Clamp((cl - 0.28f) * 1.15f, 0f, 0.72f);
    }

    static void ProceduralMoonSample(float u, float v, out float albedo, out float dU, out float dV)
    {
        float lon = u * MathF.PI * 2f;
        float lat = (v - 0.5f) * MathF.PI;
        float maria = MathF.Sin(lon * 2.0f + 0.4f) * MathF.Cos(lat * 2.2f) + MathF.Cos(lon * 4.0f - lat * 3.0f) * 0.45f;
        float crater = MathF.Sin(lon * 16f) * MathF.Cos(lat * 14f) * 0.12f;
        albedo = Math.Clamp(0.42f + maria * 0.16f + crater, 0.12f, 0.76f);
        dU = MathF.Cos(lon * 16f) * MathF.Cos(lat * 14f) * 0.45f;
        dV = -MathF.Sin(lon * 16f) * MathF.Sin(lat * 14f) * 0.45f;
    }

    static float SmoothStep(float e0, float e1, float x)
    {
        float t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    void WritePremul(int off, float pr, float pg, float pb, float a)
    {
        buffer[off] = (byte)Math.Clamp((int)(pb * 255f + 0.5f), 0, 255);
        buffer[off + 1] = (byte)Math.Clamp((int)(pg * 255f + 0.5f), 0, 255);
        buffer[off + 2] = (byte)Math.Clamp((int)(pr * 255f + 0.5f), 0, 255);
        buffer[off + 3] = (byte)Math.Clamp((int)(a * 255f + 0.5f), 0, 255);
    }

    internal static void ReleaseUnusedCache(int nextEffect)
    {
        lock (CacheLock)
        {
            cacheGeneration++;
            if (nextEffect != 25)
            {
                cachedEarthDay2K = null;
                cachedEarthDay4K = null;
                cachedEarthLights = null;
                cachedEarthSpec = null;
                cachedEarthClouds1K = null;
                cachedEarthClouds2K = null;
            }
            if (nextEffect != 26)
            {
                cachedMoon = null;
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
