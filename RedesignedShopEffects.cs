#nullable enable
using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using OffWorkWidget;
using Windows.Foundation;
using Windows.UI;

namespace OffWorkWidget.WinUI;

public sealed partial class MainWindow
{
    static bool UsesRedesignedRenderer(int effect) => effect is 1 or 2 or 9 or 11 or 12 or 13 or 17 or 20 or 22 or 25 or 26;

    int redesignedEffect;
    EffectParameters redesignedParams;
    double redesignedLastFrame, redesignedNextFrame;
    bool redesignedLightTheme;
    double redesignedFocusX, redesignedFocusY;

    readonly List<UIElement> redesignedElements = new();

    // #1 Constellation Stars
    sealed class StarNode { public double X, Y, Vx, Vy, R, Phase; public required Polygon Outer; public Polygon? Core; public required TranslateTransform Move; }
    readonly List<StarNode> constNodes = new();
    readonly List<Line> constLines = new();

    // #2 Orbital Light Rings
    sealed class OrbitSat { public int Ring; public double Ang, Speed, R; public required Ellipse Halo, Core; public required TranslateTransform HaloMove, CoreMove; }
    readonly List<Ellipse> orbitRings = new();
    readonly List<CompositeTransform> orbitRingTransforms = new();
    double orbitLastW = -1, orbitLastH = -1;
    readonly List<OrbitSat> orbitSats = new();
    static readonly double[] OrbitTiltsRad = { -15.0 * Math.PI / 180.0, 17.5 * Math.PI / 180.0 };
    static readonly double[] AuroraBaseRatios = { 0.26, 0.40, 0.33 };
    static readonly double[] AuroraSpeeds = { 0.72, 0.54, 0.88 };
    static readonly double[] AuroraAmps = { 13, 17, 11 };
    static readonly double[] FwHues = { 36, 332, 195, 278 };

    // #9 Aurora Curtains
    const int AuroraRibbonSteps = 16;
    readonly List<(Polygon Shape, PointCollection BackBuffer)> auroraRibbons = new();

    // #11 Meteor Shower
    sealed class MeteorItem { public double X, Y, Len, Speed; public required Line Tail; public required Polygon Head; public required TranslateTransform HeadMove; }
    readonly List<MeteorItem> meteorItems = new();

    // #12 Flowing Stardust River
    sealed class SandDot { public double U, Off, R, Speed, Phase; public int Band; public required Ellipse Dot; public required TranslateTransform Move; }
    readonly List<Polyline> sandCurves = new();
    readonly List<SandDot> sandDots = new();

    // #13 Magma Asteroid Ring (single-Image WriteableBitmap renderer — zero XAML DP churn or vector tessellation)
    MagmaRingRenderer? magmaRenderer;
    Image? magmaImage;

    // #25 Blue Earth & #26 Serene Moon (100% offline single-Image WriteableBitmap 3D planet renderer)
    Planet3DRenderer? planetRenderer;
    Image? planetImage;

    // #17 Silk-Trail Fireworks
    sealed class FwRocket { public double X, Y, TargetY, Vy, Hue; public required Line Trail; public required SolidColorBrush Brush; }
    sealed class FwSpark { public double X, Y, Px, Py, Vx, Vy, Alpha, Hue; public required Line Trail; public required SolidColorBrush Brush; }
    readonly List<FwRocket> fwRockets = new();
    readonly List<FwSpark> fwSparks = new();
    readonly Stack<(Line Line, SolidColorBrush Brush)> fwLinePool = new();
    double fwCooldown;

    // #20 Butterfly Dance (translucent Morpho blue & golden amber 3D flapping butterflies + pollen)
    sealed class ButterflyItem
    {
        public double X, Y, Ang, Speed, Phase, Scale, Boost;
        public required Canvas Root;
        public required CompositeTransform BodyTransform;
        public required ScaleTransform WingFlap;
        public required Ellipse Pollen;
        public required TranslateTransform PollenMove;
        public double PollenX, PollenY, PollenAlpha;
    }
    readonly List<ButterflyItem> butterflyItems = new();

    // #22 Prismatic Sunbeams
    sealed class PrismMote { public double X, Y, Vx, Vy, R, Phase, Hue; public required Ellipse Dot; public required TranslateTransform Move; }
    readonly List<Polygon> prismRays = new();
    readonly List<TranslateTransform> prismRayMoves = new();
    double prismLastW = -1, prismLastH = -1;
    readonly List<PrismMote> prismMotes = new();

    void StartRedesignedEffect(int effect, EffectParameters parameters, double width, double height)
    {
        bool light = UsesDayEffectPalette();
        if (redesignedEffect == effect)
        {
            redesignedParams = parameters;
            if (effect == 13 && magmaRenderer != null && magmaImage != null)
            {
                redesignedLightTheme = light;
                magmaImage.Width = width;
                magmaImage.Height = height;
                magmaRenderer.UpdateConfig(parameters, light);
                return;
            }
            if ((effect == 25 || effect == 26) && planetRenderer != null && planetImage != null)
            {
                redesignedLightTheme = light;
                double lw = Math.Max(32, WidgetLogicalWidth);
                double lh = Math.Max(32, WidgetLogicalHeight);
                planetImage.Width = lw;
                planetImage.Height = lh;
                planetRenderer.UpdateConfig(parameters, light, privacy.EarthTextureQuality, privacy.EarthRealSolarSync, lw, lh);
                if (!ReferenceEquals(planetImage.Source, planetRenderer.Bitmap))
                    planetImage.Source = planetRenderer.Bitmap;
                UpdateTextTransition();
                UpdateStatsTransition();
                return;
            }
            if (light != redesignedLightTheme)
            {
                StopRedesignedEffect();
            }
            else return;
        }
        StopRedesignedEffect();
        redesignedEffect = effect;
        redesignedParams = parameters;
        redesignedLightTheme = light;

        switch (effect)
        {
            case 1: InitConstellation(width, height, light); break;
            case 2: InitOrbitRings(width, height, light); break;
            case 9: InitAuroraCurtains(light); break;
            case 11: InitMeteors(width, height, light); break;
            case 12: InitStardustRiver(light); break;
            case 13: InitMagmaAsteroidRing(width, height, light); break;
            case 17: fwCooldown = 0.15; break;
            case 20: InitButterflies(width, height, light); break;
            case 22: InitPrismSunbeams(width, height, light); break;
            case 25: InitPlanet3D(false, width, height, light); break;
            case 26: InitPlanet3D(true, width, height, light); break;
        }

        redesignedLastFrame = elapsed.Elapsed.TotalSeconds;
        redesignedNextFrame = redesignedLastFrame;
        CompositionTarget.Rendering += ProtectEffectFrame(AnimateRedesignedEffect);
    }

    void StopRedesignedEffect()
    {
        if (redesignedEffect == 0 && redesignedElements.Count == 0) return;
        redesignedEffect = 0;
        CompositionTarget.Rendering -= ProtectEffectFrame(AnimateRedesignedEffect);
        foreach (var el in redesignedElements) ambientEffects.Children.Remove(el);
        redesignedElements.Clear();
        constNodes.Clear(); constLines.Clear();
        orbitRings.Clear(); orbitRingTransforms.Clear(); orbitSats.Clear();
        orbitLastW = orbitLastH = -1;
        auroraRibbons.Clear();
        meteorItems.Clear();
        sandCurves.Clear(); sandDots.Clear();
        magmaRenderer?.Dispose();
        magmaRenderer = null;
        magmaImage = null;
        planetSpinDragging = false;
        if (planetRenderer != null)
        {
            planetRenderer.Dispose();
            planetRenderer = null;
            int nextEff = shopEffectPreview ?? privacy.SelectedEffect;
            Planet3DRenderer.ReleaseUnusedCache(nextEff);
        }
        planetImage = null;
        UpdateTextTransition();
        UpdateStatsTransition();
        fwRockets.Clear(); fwSparks.Clear(); fwLinePool.Clear();
        butterflyItems.Clear();
        prismRays.Clear(); prismRayMoves.Clear(); prismMotes.Clear();
        prismLastW = prismLastH = -1;
    }

    void AddRedesigned(UIElement el)
    {
        el.IsHitTestVisible = false;
        redesignedElements.Add(el);
        ambientEffects.Children.Add(el);
    }

    static PointCollection Make4StarPoints(double r)
    {
        var pts = new PointCollection();
        for (int i = 0; i < 8; i++)
        {
            double rad = (i % 2 == 0) ? r : r * 0.22;
            double a = i * Math.PI / 4.0;
            pts.Add(new Point(Math.Cos(a) * rad, Math.Sin(a) * rad));
        }
        return pts;
    }

    void InitConstellation(double w, double h, bool light)
    {
        int count = Math.Clamp(redesignedParams.Count + 8, 10, 22);
        // Pool up to 36 connection lines
        for (int i = 0; i < 36; i++)
        {
            var line = new Line
            {
                StrokeThickness = light ? 0.65 : 0.75,
                Stroke = new SolidColorBrush(light ? Color.FromArgb(70, 99, 102, 241) : Color.FromArgb(90, 170, 215, 255)),
                Visibility = Visibility.Collapsed
            };
            constLines.Add(line);
            AddRedesigned(line);
        }
        for (int i = 0; i < count; i++)
        {
            double r = (2.6 + Random.Shared.NextDouble() * 3.0) * redesignedParams.Size;
            var move = new TranslateTransform();
            var outer = new Polygon
            {
                Points = Make4StarPoints(light ? r * 1.12 : r),
                Fill = new SolidColorBrush(light ? Color.FromArgb(220, 79, 70, 229) : Color.FromArgb(240, 235, 246, 255)),
                RenderTransform = move
            };
            AddRedesigned(outer);
            Polygon? core = null;
            if (light)
            {
                core = new Polygon
                {
                    Points = Make4StarPoints(r * 0.44),
                    Fill = new SolidColorBrush(Color.FromArgb(235, 255, 255, 255)),
                    RenderTransform = move
                };
                AddRedesigned(core);
            }
            constNodes.Add(new StarNode
            {
                X = 16 + Random.Shared.NextDouble() * Math.Max(20, w - 32),
                Y = 14 + Random.Shared.NextDouble() * Math.Max(20, h - 28),
                Vx = (Random.Shared.NextDouble() - 0.5) * 16.0,
                Vy = (Random.Shared.NextDouble() - 0.5) * 13.0,
                R = r, Phase = Random.Shared.NextDouble() * 6.28,
                Outer = outer, Core = core, Move = move
            });
        }
    }

    void InitOrbitRings(double w, double h, bool light)
    {
        orbitLastW = orbitLastH = -1;
        Color[] ringCols = light
            ? new[] { Color.FromArgb(62, 68, 118, 226), Color.FromArgb(56, 126, 86, 218) }
            : new[] { Color.FromArgb(72, 135, 210, 255), Color.FromArgb(64, 196, 155, 255) };
        double[] tilts = { -15.0, 17.5 };
        for (int i = 0; i < 2; i++)
        {
            var tx = new CompositeTransform { Rotation = tilts[i] };
            var ell = new Ellipse
            {
                Stroke = new SolidColorBrush(ringCols[i]),
                StrokeThickness = 1.0,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = tx
            };
            orbitRings.Add(ell);
            orbitRingTransforms.Add(tx);
            AddRedesigned(ell);
        }
        int satCount = Math.Clamp(redesignedParams.Count / 5, 3, 6);
        for (int i = 0; i < satCount; i++)
        {
            int ring = i % 2;
            Color col = light
                ? (ring == 0 ? Color.FromArgb(235, 58, 112, 224) : Color.FromArgb(235, 124, 82, 216))
                : (ring == 0 ? Color.FromArgb(245, 224, 244, 255) : Color.FromArgb(245, 232, 215, 255));
            Color haloCol = light
                ? (ring == 0 ? Color.FromArgb(70, 68, 118, 226) : Color.FromArgb(65, 126, 86, 218))
                : (ring == 0 ? Color.FromArgb(85, 120, 205, 255) : Color.FromArgb(80, 190, 145, 255));
            double r = (2.2 + (i % 2) * 0.9) * redesignedParams.Size;
            var haloMove = new TranslateTransform();
            var coreMove = new TranslateTransform();
            var halo = new Ellipse { Width = r * 5.2, Height = r * 5.2, Fill = new SolidColorBrush(haloCol), RenderTransform = haloMove };
            var core = new Ellipse { Width = r * 2.0, Height = r * 2.0, Fill = new SolidColorBrush(col), RenderTransform = coreMove };
            AddRedesigned(halo);
            AddRedesigned(core);
            orbitSats.Add(new OrbitSat
            {
                Ring = ring,
                Ang = i * (Math.PI * 2.0 / satCount),
                Speed = (ring == 0 ? 0.85 : -0.68),
                R = r, Halo = halo, Core = core, HaloMove = haloMove, CoreMove = coreMove
            });
        }
    }

    void InitAuroraCurtains(bool light)
    {
        Color[] cols = light
            ? new[] { Color.FromArgb(52, 18, 175, 142), Color.FromArgb(46, 42, 128, 224), Color.FromArgb(42, 128, 72, 214) }
            : new[] { Color.FromArgb(68, 56, 232, 182), Color.FromArgb(60, 86, 180, 255), Color.FromArgb(54, 168, 110, 255) };
        for (int i = 0; i < 3; i++)
        {
            var grad = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            grad.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0, cols[i].R, cols[i].G, cols[i].B), Offset = 0 });
            grad.GradientStops.Add(new GradientStop { Color = cols[i], Offset = 0.58 });
            grad.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0, cols[i].R, cols[i].G, cols[i].B), Offset = 1 });
            var front = new PointCollection();
            var back = new PointCollection();
            for (int point = 0; point < AuroraRibbonSteps + 3; point++)
            {
                front.Add(default);
                back.Add(default);
            }
            var poly = new Polygon { Fill = grad, Points = front };
            auroraRibbons.Add((poly, back));
            AddRedesigned(poly);
        }
    }

    void InitMeteors(double w, double h, bool light)
    {
        int count = Math.Clamp(redesignedParams.Count, 2, 8);
        for (int i = 0; i < count; i++)
        {
            var grad = new LinearGradientBrush { StartPoint = new Point(0, 1), EndPoint = new Point(1, 0) };
            grad.GradientStops.Add(new GradientStop { Color = light ? Color.FromArgb(230, 35, 105, 215) : Color.FromArgb(245, 255, 255, 255), Offset = 0 });
            grad.GradientStops.Add(new GradientStop { Color = light ? Color.FromArgb(110, 85, 150, 235) : Color.FromArgb(135, 155, 215, 255), Offset = 0.45 });
            grad.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0, 155, 215, 255), Offset = 1 });
            var tail = new Line { Stroke = grad, StrokeThickness = 2.0 * redesignedParams.Size, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
            var headMove = new TranslateTransform();
            var head = new Polygon
            {
                Points = Make4StarPoints(4.2 * redesignedParams.Size),
                Fill = new SolidColorBrush(light ? Color.FromArgb(240, 37, 99, 235) : Color.FromArgb(255, 255, 255, 255)),
                RenderTransform = headMove
            };
            AddRedesigned(tail);
            AddRedesigned(head);
            meteorItems.Add(new MeteorItem
            {
                X = 60 + Random.Shared.NextDouble() * (w + 60),
                Y = -15 - i * 38,
                Len = (36 + Random.Shared.NextDouble() * 30) * redesignedParams.Size,
                Speed = 145 + Random.Shared.NextDouble() * 95,
                Tail = tail, Head = head, HeadMove = headMove
            });
        }
    }

    void InitStardustRiver(bool light)
    {
        for (int b = 0; b < 2; b++)
        {
            var curve = new Polyline
            {
                StrokeThickness = 6.5,
                StrokeLineJoin = PenLineJoin.Round,
                Stroke = new SolidColorBrush(b == 0
                    ? (light ? Color.FromArgb(38, 56, 132, 220) : Color.FromArgb(40, 150, 215, 255))
                    : (light ? Color.FromArgb(34, 128, 90, 215) : Color.FromArgb(34, 215, 175, 255)))
            };
            sandCurves.Add(curve);
            AddRedesigned(curve);
        }
        int dotCount = Math.Clamp(redesignedParams.Count + 10, 20, 40);
        for (int i = 0; i < dotCount; i++)
        {
            int band = i % 2;
            double r = (1.1 + Random.Shared.NextDouble() * 1.7) * redesignedParams.Size;
            var move = new TranslateTransform();
            var dot = new Ellipse
            {
                Width = r * 2, Height = r * 2,
                Fill = new SolidColorBrush(band == 0
                    ? (light ? Color.FromArgb(220, 38, 122, 218) : Color.FromArgb(240, 175, 232, 255))
                    : (light ? Color.FromArgb(215, 122, 82, 214) : Color.FromArgb(235, 225, 192, 255))),
                RenderTransform = move
            };
            AddRedesigned(dot);
            sandDots.Add(new SandDot
            {
                U = i / (double)dotCount,
                Band = band,
                Off = (Random.Shared.NextDouble() - 0.5) * 16.0,
                R = r,
                Speed = 0.08 + Random.Shared.NextDouble() * 0.07,
                Phase = Random.Shared.NextDouble() * 6.28,
                Dot = dot, Move = move
            });
        }
    }

    void InitPrismSunbeams(double w, double h, bool light)
    {
        prismLastW = prismLastH = -1;
        Color[] midCols = light
            ? new[] { Color.FromArgb(48, 90, 195, 255), Color.FromArgb(48, 255, 150, 210), Color.FromArgb(46, 255, 196, 88) }
            : new[] { Color.FromArgb(38, 145, 225, 255), Color.FromArgb(36, 255, 195, 240), Color.FromArgb(34, 255, 232, 165) };
        for (int i = 0; i < 3; i++)
        {
            var grad = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
            grad.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0, midCols[i].R, midCols[i].G, midCols[i].B), Offset = 0 });
            grad.GradientStops.Add(new GradientStop { Color = midCols[i], Offset = 0.5 });
            grad.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0, midCols[i].R, midCols[i].G, midCols[i].B), Offset = 1 });
            var move = new TranslateTransform();
            var ray = new Polygon { Fill = grad, RenderTransform = move };
            prismRays.Add(ray);
            prismRayMoves.Add(move);
            AddRedesigned(ray);
        }
        int moteCount = Math.Clamp(redesignedParams.Count + 6, 12, 24);
        for (int i = 0; i < moteCount; i++)
        {
            double hue = (i * 47) % 360;
            double r = (1.6 + Random.Shared.NextDouble() * 2.2) * redesignedParams.Size;
            var move = new TranslateTransform();
            var dot = new Ellipse
            {
                Width = r * 2.4, Height = r * 2.4,
                Fill = new SolidColorBrush(HslToColor(hue, 0.92, light ? 0.56 : 0.80, 220)),
                RenderTransform = move
            };
            AddRedesigned(dot);
            prismMotes.Add(new PrismMote
            {
                X = Random.Shared.NextDouble() * w, Y = Random.Shared.NextDouble() * h,
                Vx = 6 + Random.Shared.NextDouble() * 9, Vy = -5 - Random.Shared.NextDouble() * 8,
                R = r, Phase = Random.Shared.NextDouble() * 6.28, Hue = hue, Dot = dot, Move = move
            });
        }
    }

    void AnimateRedesignedEffect(object? sender, object args)
    {
        if (windowSleepPaused || minimalIdleActive) return;
        if (disposed || exiting || redesignedEffect == 0 || !uiSettings.AnimationsEnabled || !IsWindowVisible(hwnd) || IsIconic(hwnd))
        {
            ClearAmbientShopEffects();
            return;
        }
        if (layoutTransitionActive || IsScalePreviewAnimating || windowSleepPaused)
        {
            redesignedLastFrame = elapsed.Elapsed.TotalSeconds;
            return;
        }

        // Present ready background frames immediately on VSync (zero-latency upload, <0.1ms)
        if ((!isDragging && !settingsWindowDragging) || !desktopSource.UploadedAtlasThisFrame)
        {
            if (redesignedEffect == 13) magmaRenderer?.TryPresentOnUiThread();
            else if (redesignedEffect is 25 or 26) planetRenderer?.TryPresentOnUiThread();
        }

        double now = elapsed.Elapsed.TotalSeconds;
        bool isHeavy3D = redesignedEffect is 13 or 25 or 26;
        bool activeDrag = isDragging && dragMoved;
        double targetInterval = GetAdaptiveEffectFrameInterval(isHeavy3D, activeDrag, out int targetFps);
        if (now + GetAdaptiveEffectPacingTolerance(targetInterval) < redesignedNextFrame) return;
        double dt = EffectFrameRatePolicy.ComputeSafeDeltaTime(now - redesignedLastFrame, desktopSource?.ExactDisplayRefreshHz ?? 60.0, 0.05);
        redesignedLastFrame = now;
        redesignedNextFrame = Math.Max(redesignedNextFrame + targetInterval, now + targetInterval * 0.5);
        long frameWorkStart = StartAdaptiveEffectFrameSample();

        double w = surface.Width / PhysicalScale;
        double h = surface.Height / PhysicalScale;
        if (w < 32 || h < 32) return;

        bool light = UsesDayEffectPalette();
        if (light != redesignedLightTheme)
        {
            int cur = redesignedEffect;
            var prm = redesignedParams;
            StartRedesignedEffect(cur, prm, w, h);
            return;
        }

        double speed = redesignedParams.Speed;
        double opacity = redesignedParams.Opacity / 100.0;

        Point pointer = default;
        bool inside = !isDragging && TryGetHoverPoint(out pointer);
        pointer = new Point(pointer.X / PhysicalScale, pointer.Y / PhysicalScale);
        inside &= pointer.X >= 0 && pointer.Y >= 0 && pointer.X <= w && pointer.Y <= h;
        double targetFx = inside ? (pointer.X - w * 0.5) / Math.Max(1, w * 0.5) : 0;
        double targetFy = inside ? (pointer.Y - h * 0.5) / Math.Max(1, h * 0.5) : 0;
        redesignedFocusX += (targetFx - redesignedFocusX) * Math.Min(1, dt * 6.5);
        redesignedFocusY += (targetFy - redesignedFocusY) * Math.Min(1, dt * 6.5);

        switch (redesignedEffect)
        {
            case 1: StepConstellation(now, dt, w, h, speed, opacity, pointer, inside); break;
            case 2: StepOrbitRings(now, dt, w, h, speed, opacity, inside); break;
            case 9: StepAuroraCurtains(now, w, h, speed, opacity); break;
            case 11: StepMeteors(dt, w, h, speed, opacity, pointer, inside); break;
            case 12: StepStardustRiver(now, dt, w, h, speed, opacity, pointer, inside); break;
            case 13: StepMagmaAsteroidRing(now, dt, w, h, speed, opacity, light, pointer, inside); break;
            case 17: StepFireworks(now, dt, w, h, speed, opacity, light, pointer, inside); break;
            case 20: StepButterflies(now, dt, w, h, speed, opacity, pointer, inside); break;
            case 22: StepPrismSunbeams(now, dt, w, h, speed, opacity, pointer, inside); break;
            case 25:
            case 26: StepPlanet3D(now, dt, w, h, speed, opacity); break;
        }
        RecordAdaptiveEffectFrameCost(frameWorkStart, isHeavy3D, targetFps, activeDrag);
    }

    void StepConstellation(double now, double dt, double w, double h, double speed, double op, Point pointer, bool inside)
    {
        foreach (var s in constNodes)
        {
            if (inside)
            {
                double pdx = pointer.X - s.X, pdy = pointer.Y - s.Y;
                double pd = Math.Sqrt(pdx * pdx + pdy * pdy);
                if (pd > 18 && pd < 85)
                {
                    double pull = (1.0 - pd / 85.0) * 26.0 * dt;
                    s.X += (pdx / pd) * pull;
                    s.Y += (pdy / pd) * pull;
                }
            }
            s.X += s.Vx * speed * dt; s.Y += s.Vy * speed * dt;
            if (s.X < 10) { s.X = 10; s.Vx = Math.Abs(s.Vx); }
            else if (s.X > w - 10) { s.X = w - 10; s.Vx = -Math.Abs(s.Vx); }
            if (s.Y < 10) { s.Y = 10; s.Vy = Math.Abs(s.Vy); }
            else if (s.Y > h - 10) { s.Y = h - 10; s.Vy = -Math.Abs(s.Vy); }
            s.Move.X = s.X; s.Move.Y = s.Y;
            double tw = 0.48 + 0.52 * Math.Sin(now * 2.4 * speed + s.Phase);
            s.Outer.Opacity = (0.55 + tw * 0.42) * op;
            if (s.Core != null) s.Core.Opacity = (0.72 + tw * 0.28) * op;
        }
        int lineIdx = 0;
        double maxDist = Math.Min(72, w * 0.25);
        for (int i = 0; i < constNodes.Count && lineIdx < constLines.Count; i++)
        {
            for (int j = i + 1; j < constNodes.Count && lineIdx < constLines.Count; j++)
            {
                double dx = constNodes[i].X - constNodes[j].X;
                double dy = constNodes[i].Y - constNodes[j].Y;
                double d = Math.Sqrt(dx * dx + dy * dy);
                if (d < maxDist)
                {
                    var ln = constLines[lineIdx++];
                    ln.X1 = constNodes[i].X; ln.Y1 = constNodes[i].Y;
                    ln.X2 = constNodes[j].X; ln.Y2 = constNodes[j].Y;
                    ln.Opacity = (1.0 - d / maxDist) * op;
                    ln.Visibility = Visibility.Visible;
                }
            }
        }
        if (inside)
        {
            foreach (var s in constNodes)
            {
                if (lineIdx >= constLines.Count) break;
                double d = Math.Sqrt((s.X - pointer.X) * (s.X - pointer.X) + (s.Y - pointer.Y) * (s.Y - pointer.Y));
                if (d < maxDist * 1.15)
                {
                    var ln = constLines[lineIdx++];
                    ln.X1 = s.X; ln.Y1 = s.Y; ln.X2 = pointer.X; ln.Y2 = pointer.Y;
                    ln.Opacity = (1.0 - d / (maxDist * 1.15)) * 0.9 * op;
                    ln.Visibility = Visibility.Visible;
                }
            }
        }
        for (int k = lineIdx; k < constLines.Count; k++) constLines[k].Visibility = Visibility.Collapsed;
    }

    void StepOrbitRings(double now, double dt, double w, double h, double speed, double op, bool inside)
    {
        double cx = w * 0.5 + redesignedFocusX * 16.0, cy = h * 0.48 + redesignedFocusY * 10.0;
        if (inside) speed *= 1.35;
        double rx0 = w * 0.39, rx1 = w * 0.34;
        double ry0 = h * 0.26, ry1 = h * 0.22;
        bool resized = Math.Abs(w - orbitLastW) > 0.5 || Math.Abs(h - orbitLastH) > 0.5;
        if (resized) { orbitLastW = w; orbitLastH = h; }

        for (int i = 0; i < orbitRings.Count; i++)
        {
            double rx = i == 0 ? rx0 : rx1;
            double ry = i == 0 ? ry0 : ry1;
            var ell = orbitRings[i];
            if (resized) { ell.Width = rx * 2; ell.Height = ry * 2; }
            ell.Opacity = op;
            var tx = orbitRingTransforms[i];
            tx.TranslateX = cx - rx;
            tx.TranslateY = cy - ry;
        }
        foreach (var sat in orbitSats)
        {
            sat.Ang += sat.Speed * speed * dt;
            double rx = sat.Ring == 0 ? rx0 : rx1;
            double ry = sat.Ring == 0 ? ry0 : ry1;
            double tilt = OrbitTiltsRad[sat.Ring];
            double lx = Math.Cos(sat.Ang) * rx, ly = Math.Sin(sat.Ang) * ry;
            double x = cx + lx * Math.Cos(tilt) - ly * Math.Sin(tilt);
            double y = cy + lx * Math.Sin(tilt) + ly * Math.Cos(tilt);
            sat.Halo.Opacity = op; sat.Core.Opacity = op;
            sat.HaloMove.X = x - sat.Halo.Width * 0.5;
            sat.HaloMove.Y = y - sat.Halo.Height * 0.5;
            sat.CoreMove.X = x - sat.Core.Width * 0.5;
            sat.CoreMove.Y = y - sat.Core.Height * 0.5;
        }
    }

    void StepAuroraCurtains(double now, double w, double h, double speed, double op)
    {
        for (int i = 0; i < auroraRibbons.Count; i++)
        {
            const int steps = AuroraRibbonSteps;
            var (ribbon, pts) = auroraRibbons[i];
            double baseY = h * AuroraBaseRatios[i];
            double spd = AuroraSpeeds[i];
            double amp = AuroraAmps[i];
            for (int s = 0; s <= steps; s++)
            {
                double x = w * s / steps;
                double y = baseY + redesignedFocusY * 10.0 + Math.Sin(x * 0.022 + now * spd * speed + i * 1.7 + redesignedFocusX * 1.4) * (amp + Math.Abs(redesignedFocusX) * 5.0);
                pts[s] = new Point(x, y);
            }
            pts[steps + 1] = new Point(w, 0);
            pts[steps + 2] = new Point(0, 0);
            // Mutate only the detached collection so XAML invalidates the shape once per frame.
            var previous = ribbon.Points;
            ribbon.Points = pts;
            auroraRibbons[i] = (ribbon, previous);
            if (ribbon.Opacity != op) ribbon.Opacity = op;
        }
    }

    void StepMeteors(double dt, double w, double h, double speed, double op, Point pointer, bool inside)
    {
        foreach (var m in meteorItems)
        {
            m.X -= m.Speed * 1.35 * speed * dt;
            m.Y += m.Speed * 0.68 * speed * dt;
            if (inside)
            {
                double dx = m.X - pointer.X, dy = m.Y - pointer.Y;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                if (dist > 1 && dist < 48)
                {
                    double push = (1.0 - dist / 48.0) * 85.0 * dt;
                    m.X += (dx / dist) * push;
                    m.Y += (dy / dist) * push;
                }
            }
            if (m.X < -m.Len - 20 || m.Y > h + 40)
            {
                m.X = w * 0.28 + Random.Shared.NextDouble() * (w * 0.95);
                m.Y = -12 - Random.Shared.NextDouble() * 45;
            }
            m.Tail.X1 = m.X; m.Tail.Y1 = m.Y;
            m.Tail.X2 = m.X + m.Len; m.Tail.Y2 = m.Y - m.Len * 0.5;
            m.Tail.Opacity = op;
            m.HeadMove.X = m.X; m.HeadMove.Y = m.Y;
            m.Head.Opacity = op;
        }
    }

    void StepStardustRiver(double now, double dt, double w, double h, double speed, double op, Point pointer, bool inside)
    {
        for (int b = 0; b < sandCurves.Count; b++)
        {
            const int steps = 20;
            const int total = steps + 1;
            var pts = sandCurves[b].Points;
            if (pts == null || pts.Count != total)
            {
                pts = new PointCollection();
                for (int k = 0; k < total; k++) pts.Add(default);
                sandCurves[b].Points = pts;
            }
            for (int s = 0; s <= steps; s++)
            {
                double u = s / (double)steps;
                double x = u * w;
                double y = h * (0.74 - u * 0.48) + Math.Sin(u * 5.2 + now * 0.85 * speed + b * 2.4) * 14.0;
                pts[s] = new Point(x, y);
            }
            sandCurves[b].Opacity = op;
        }
        foreach (var d in sandDots)
        {
            d.U = (d.U + d.Speed * speed * dt) % 1.0;
            double x = d.U * w;
            double y = h * (0.74 - d.U * 0.48) + Math.Sin(d.U * 5.2 + now * 0.85 * speed + d.Band * 2.4) * 14.0 + d.Off;
            if (inside)
            {
                double dx = x - pointer.X, dy = y - pointer.Y;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                if (dist > 1 && dist < 44)
                {
                    double push = (1.0 - dist / 44.0) * 18.0;
                    x += (dx / dist) * push;
                    y += (dy / dist) * push;
                }
            }
            double edge = Math.Sin(d.U * Math.PI);
            double tw = 0.45 + 0.55 * Math.Sin(now * 3.0 + d.Phase);
            d.Dot.Opacity = Math.Clamp(edge * tw * op, 0, 1);
            d.Move.X = x - d.R;
            d.Move.Y = y - d.R;
        }
    }

    (Line Line, SolidColorBrush Brush) RentFwLine(double thickness, Color color)
    {
        if (fwLinePool.Count > 0)
        {
            var item = fwLinePool.Pop();
            item.Line.StrokeThickness = thickness;
            item.Brush.Color = color;
            item.Line.Visibility = Visibility.Visible;
            return item;
        }
        var brush = new SolidColorBrush(color);
        var line = new Line
        {
            StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Stroke = brush
        };
        AddRedesigned(line);
        return (line, brush);
    }

    void ReturnFwLine(Line line, SolidColorBrush brush)
    {
        if (fwLinePool.Count < 72)
        {
            line.Visibility = Visibility.Collapsed;
            line.Opacity = 0;
            fwLinePool.Push((line, brush));
        }
        else
        {
            ambientEffects.Children.Remove(line);
            redesignedElements.Remove(line);
        }
    }

    void StepFireworks(double now, double dt, double w, double h, double speed, double op, bool light, Point pointer, bool inside)
    {
        fwCooldown -= dt * speed;
        Point? clickPt = ambientClick;
        bool clickedBurst = clickPt.HasValue;
        if (clickedBurst) ambientClick = null;
        if ((clickedBurst || fwCooldown <= 0) && fwRockets.Count < 3 && fwSparks.Count < 64)
        {
            if (!clickedBurst) fwCooldown = 0.92;
            double x = clickedBurst
                ? Math.Clamp(clickPt!.Value.X, 18, Math.Max(18, w - 18))
                : (inside
                    ? Math.Clamp(pointer.X + (Random.Shared.NextDouble() - 0.5) * 44.0, 22, Math.Max(22, w - 22))
                    : (Random.Shared.NextDouble() < 0.5
                        ? (w * 0.14 + Random.Shared.NextDouble() * w * 0.22)
                        : (w * 0.64 + Random.Shared.NextDouble() * w * 0.22)));
            double targetY = clickedBurst
                ? Math.Clamp(clickPt!.Value.Y, 18, Math.Max(24, h * 0.72))
                : h * (0.16 + Random.Shared.NextDouble() * 0.30);
            double hue = FwHues[Random.Shared.Next(FwHues.Length)];
            var (trail, brush) = RentFwLine(1.6, HslToColor(hue, 0.92, light ? 0.46 : 0.78, 210));
            fwRockets.Add(new FwRocket { X = x, Y = clickedBurst ? targetY + 2 : h + 4, TargetY = targetY, Vy = 165, Hue = hue, Trail = trail, Brush = brush });
        }
        for (int i = fwRockets.Count - 1; i >= 0; i--)
        {
            var rk = fwRockets[i];
            rk.Y -= rk.Vy * speed * dt;
            rk.Trail.X1 = rk.X; rk.Trail.Y1 = rk.Y;
            rk.Trail.X2 = rk.X; rk.Trail.Y2 = rk.Y + 12;
            rk.Trail.Opacity = op;
            if (rk.Y <= rk.TargetY)
            {
                ReturnFwLine(rk.Trail, rk.Brush);
                int count = Math.Clamp(redesignedParams.Count, 12, 20);
                for (int k = 0; k < count; k++)
                {
                    double a = (k / (double)count) * Math.PI * 2.0 + (Random.Shared.NextDouble() - 0.5) * 0.15;
                    double sp = (52 + Random.Shared.NextDouble() * 68) * redesignedParams.Size;
                    double shue = rk.Hue + (k % 2 == 0 ? 0 : 28);
                    var (sl, sb) = RentFwLine(1.7, HslToColor(shue, 0.95, light ? 0.46 : 0.74, 240));
                    fwSparks.Add(new FwSpark { X = rk.X, Y = rk.Y, Px = rk.X, Py = rk.Y, Vx = Math.Cos(a) * sp, Vy = Math.Sin(a) * sp, Alpha = 1.0, Hue = shue, Trail = sl, Brush = sb });
                }
                fwRockets.RemoveAt(i);
            }
        }
        for (int i = fwSparks.Count - 1; i >= 0; i--)
        {
            var sp = fwSparks[i];
            sp.Px = sp.X; sp.Py = sp.Y;
            double drag = Math.Pow(0.24, dt);
            sp.Vx *= drag; sp.Vy = sp.Vy * drag + 95.0 * dt;
            sp.X += sp.Vx * speed * dt; sp.Y += sp.Vy * speed * dt;
            sp.Alpha -= 0.92 * speed * dt;
            if (sp.Alpha <= 0.03)
            {
                ReturnFwLine(sp.Trail, sp.Brush);
                fwSparks.RemoveAt(i);
                continue;
            }
            double tw = 0.7 + 0.3 * Math.Sin(now * 22.0 + i);
            sp.Trail.X1 = sp.Px - sp.Vx * 0.035; sp.Trail.Y1 = sp.Py - sp.Vy * 0.035;
            sp.Trail.X2 = sp.X; sp.Trail.Y2 = sp.Y;
            sp.Trail.Opacity = Math.Clamp(sp.Alpha * tw * op, 0, 1);
        }
    }

    void StepPrismSunbeams(double now, double dt, double w, double h, double speed, double op, Point pointer, bool inside)
    {
        bool resized = Math.Abs(w - prismLastW) > 0.5 || Math.Abs(h - prismLastH) > 0.5;
        if (resized) { prismLastW = w; prismLastH = h; }
        for (int i = 0; i < prismRays.Count; i++)
        {
            double shift = Math.Sin(now * 0.55 * speed + i * 2.1) * 26.0 + redesignedFocusX * 28.0;
            if (resized || prismRays[i].Points == null || prismRays[i].Points.Count != 4)
            {
                double bx = w * (0.20 + i * 0.28);
                var pts = prismRays[i].Points;
                if (pts == null || pts.Count != 4)
                {
                    pts = new PointCollection { default, default, default, default };
                    prismRays[i].Points = pts;
                }
                pts[0] = new Point(bx - 18, 0);
                pts[1] = new Point(bx + 22, 0);
                pts[2] = new Point(bx + 82, h);
                pts[3] = new Point(bx + 32, h);
            }
            prismRayMoves[i].X = shift;
            prismRays[i].Opacity = op;
        }
        foreach (var m in prismMotes)
        {
            m.X += m.Vx * speed * dt; m.Y += m.Vy * speed * dt;
            if (inside)
            {
                double dx = m.X - pointer.X, dy = m.Y - pointer.Y;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                if (dist > 1 && dist < 44)
                {
                    double push = (1.0 - dist / 44.0) * 70.0 * dt;
                    m.X += (dx / dist) * push;
                    m.Y += (dy / dist) * push;
                }
            }
            if (m.X > w + 8) m.X = -8;
            if (m.Y < -8) { m.Y = h + 8; m.X = Random.Shared.NextDouble() * w; }
            double tw = 0.25 + 0.75 * Math.Pow(0.5 + 0.5 * Math.Sin(now * 2.2 + m.Phase), 2);
            m.Dot.Opacity = Math.Clamp(tw * 0.8 * op, 0, 1);
            m.Move.X = m.X - m.R;
            m.Move.Y = m.Y - m.R;
        }
    }

    void InitButterflies(double w, double h, bool light)
    {
        int count = Math.Clamp(redesignedParams.Count, 4, 14);
        for (int i = 0; i < count; i++)
        {
            bool isBlue = (i % 2 == 0);
            Color wingColor = isBlue
                ? (light ? Color.FromArgb(228, 37, 132, 235) : Color.FromArgb(222, 96, 186, 255))
                : (light ? Color.FromArgb(228, 217, 134, 24) : Color.FromArgb(222, 246, 198, 92));
            Color innerColor = isBlue
                ? (light ? Color.FromArgb(170, 125, 198, 255) : Color.FromArgb(175, 186, 230, 253))
                : (light ? Color.FromArgb(170, 253, 212, 118) : Color.FromArgb(175, 254, 240, 178));
            Color bodyColor = light ? Color.FromArgb(190, 55, 65, 81) : Color.FromArgb(175, 241, 245, 249);
            var wingBrush = new SolidColorBrush(wingColor);
            var innerBrush = new SolidColorBrush(innerColor);

            var wingGroup = new Canvas { Width = 26, Height = 20, IsHitTestVisible = false };
            var wingFlap = new ScaleTransform { CenterX = 13, CenterY = 10, ScaleX = 1, ScaleY = 1 };
            wingGroup.RenderTransform = wingFlap;

            // Left & right forewings + hindwings matching the luminous rounded-wing silhouette
            void AddWing(double cx, double cy, double rx, double ry, double rotDeg, Brush fill)
            {
                var e = new Ellipse
                {
                    Width = rx * 2,
                    Height = ry * 2,
                    Fill = fill,
                    IsHitTestVisible = false,
                    RenderTransform = new RotateTransform { Angle = rotDeg, CenterX = rx, CenterY = ry }
                };
                Canvas.SetLeft(e, cx - rx);
                Canvas.SetTop(e, cy - ry);
                wingGroup.Children.Add(e);
            }

            // Left & right upper forewings
            AddWing(7.2, 7.2, 6.2, 4.6, -22, wingBrush);
            AddWing(18.8, 7.2, 6.2, 4.6, 22, wingBrush);
            // Soft luminous wing highlights
            AddWing(7.6, 6.8, 3.0, 2.1, -22, innerBrush);
            AddWing(18.4, 6.8, 3.0, 2.1, 22, innerBrush);
            // Left & right lower hindwings
            AddWing(8.8, 13.4, 4.4, 3.3, 20, wingBrush);
            AddWing(17.2, 13.4, 4.4, 3.3, -20, wingBrush);

            // Delicate center body
            var thorax = new Ellipse { Width = 2.6, Height = 9.0, Fill = new SolidColorBrush(bodyColor), IsHitTestVisible = false };
            Canvas.SetLeft(thorax, 13 - 1.3);
            Canvas.SetTop(thorax, 5.5);

            var root = new Canvas { Width = 26, Height = 20, IsHitTestVisible = false };
            root.Children.Add(wingGroup);
            root.Children.Add(thorax);

            double scale = (0.78 + Random.Shared.NextDouble() * 0.36) * redesignedParams.Size;
            var bodyTx = new CompositeTransform { CenterX = 13, CenterY = 10, ScaleX = scale, ScaleY = scale };
            root.RenderTransform = bodyTx;

            var pollenMove = new TranslateTransform();
            var pollen = new Ellipse
            {
                Width = 3.2,
                Height = 3.2,
                Fill = new SolidColorBrush(innerColor),
                Opacity = 0,
                IsHitTestVisible = false,
                RenderTransform = pollenMove
            };
            AddRedesigned(pollen);
            AddRedesigned(root);

            double bx = 18 + Random.Shared.NextDouble() * Math.Max(10, w - 36);
            double by = 18 + Random.Shared.NextDouble() * Math.Max(10, h - 36);
            butterflyItems.Add(new ButterflyItem
            {
                X = bx,
                Y = by,
                Ang = Random.Shared.NextDouble() * Math.PI * 2,
                Speed = 26 + Random.Shared.NextDouble() * 22,
                Phase = Random.Shared.NextDouble() * Math.PI * 2,
                Scale = scale,
                Root = root,
                BodyTransform = bodyTx,
                WingFlap = wingFlap,
                Pollen = pollen,
                PollenMove = pollenMove,
                PollenX = bx,
                PollenY = by,
                PollenAlpha = 0
            });
        }
    }

    void StepButterflies(double now, double dt, double w, double h, double speed, double op, Point pointer, bool inside)
    {
        foreach (var b in butterflyItems)
        {
            // Organic curved flight drift
            b.Ang += Math.Sin(now * 1.45 + b.Phase) * 1.45 * dt;

            // Gentle hover reaction: flutter faster and dart gracefully away from cursor
            if (inside)
            {
                double dx = b.X - pointer.X;
                double dy = b.Y - pointer.Y;
                double d2 = dx * dx + dy * dy;
                if (d2 < 56 * 56 && d2 > 4)
                {
                    double away = Math.Atan2(dy, dx);
                    double diff = Math.Atan2(Math.Sin(away - b.Ang), Math.Cos(away - b.Ang));
                    b.Ang += diff * Math.Min(1, dt * 7.5);
                    b.Boost = Math.Min(1.9, b.Boost + dt * 5.0);
                }
            }
            b.Boost = Math.Max(0, b.Boost - dt * 2.2);

            double curSp = b.Speed * speed * (1.0 + b.Boost * 0.9);
            b.X += Math.Cos(b.Ang) * curSp * dt;
            b.Y += Math.Sin(b.Ang) * curSp * dt;

            if (b.X < 16) { b.X = 16; b.Ang = Math.PI - b.Ang; }
            else if (b.X > w - 16) { b.X = w - 16; b.Ang = Math.PI - b.Ang; }
            if (b.Y < 16) { b.Y = 16; b.Ang = -b.Ang; }
            else if (b.Y > h - 16) { b.Y = h - 16; b.Ang = -b.Ang; }

            double flapFreq = (9.0 + b.Boost * 6.5) * Math.Max(0.65, speed);
            double flap = 0.24 + 0.76 * Math.Abs(Math.Sin(now * flapFreq + b.Phase));
            b.WingFlap.ScaleX = flap;

            b.BodyTransform.Rotation = (b.Ang + Math.PI * 0.5) * (180.0 / Math.PI);
            b.BodyTransform.TranslateX = b.X - 13;
            b.BodyTransform.TranslateY = b.Y - 10;
            b.Root.Opacity = op * 0.92;

            // Soft trailing pollen sparkle
            b.PollenAlpha -= dt * 0.95;
            if (b.PollenAlpha <= 0)
            {
                b.PollenX = b.X - Math.Cos(b.Ang) * 6;
                b.PollenY = b.Y - Math.Sin(b.Ang) * 6;
                b.PollenAlpha = 0.65 + Random.Shared.NextDouble() * 0.3;
            }
            else
            {
                b.PollenY += dt * 8.0;
            }
            b.PollenMove.X = b.PollenX - 1.6;
            b.PollenMove.Y = b.PollenY - 1.6;
            b.Pollen.Opacity = Math.Max(0, b.PollenAlpha) * op * 0.65;
        }
    }

    // === #13 Magma Asteroid Ring (Single WriteableBitmap Image) ===
    void InitMagmaAsteroidRing(double w, double h, bool light)
    {
        magmaRenderer = new MagmaRingRenderer(redesignedParams, light);
        magmaImage = new Image
        {
            Width = Math.Max(32, w),
            Height = Math.Max(32, h),
            Stretch = Stretch.Fill,
            Source = magmaRenderer.Bitmap
        };
        AddRedesigned(magmaImage);
    }

    void StepMagmaAsteroidRing(double now, double dt, double w, double h, double speed, double op, bool light, Point pointer, bool inside)
    {
        if (magmaRenderer == null || magmaImage == null) return;
        if (minimalIdleActive || windowSleepPaused) return;
        if (Math.Abs(magmaImage.Width - w) > 0.5 || Math.Abs(magmaImage.Height - h) > 0.5)
        {
            magmaImage.Width = w;
            magmaImage.Height = h;
        }
        bool allowPresent = (!isDragging && !settingsWindowDragging) || !desktopSource.UploadedAtlasThisFrame;
        magmaRenderer.StepAndPresent(now, dt, w, h, speed, op, pointer, inside, allowPresent);
    }

    void InitPlanet3D(bool moon, double w, double h, bool light)
    {
        double lw = Math.Max(32, WidgetLogicalWidth);
        double lh = Math.Max(32, WidgetLogicalHeight);
        planetRenderer = new Planet3DRenderer(moon, redesignedParams, light, privacy.EarthTextureQuality, privacy.EarthRealSolarSync, lw, lh);
        UpdateTextTransition();
        UpdateStatsTransition();
        planetImage = new Image
        {
            Source = planetRenderer.Bitmap,
            Width = lw,
            Height = lh,
            Stretch = Stretch.Fill,
            IsHitTestVisible = false
        };
        AddRedesigned(planetImage);
    }

    void StepPlanet3D(double now, double dt, double w, double h, double speed, double op)
    {
        if (planetRenderer == null || planetImage == null) return;
        if (minimalIdleActive || windowSleepPaused) return;
        if (isDragging && dragMoved)
            planetRenderer.ApplyWindowDragVelocity(dragVelX, dragVelY, dt);
        double lw = Math.Max(32, (petTransitionActive || stealthTransitionActive) && card.Width > 32
            ? card.Width / PhysicalScale
            : WidgetLogicalWidth);
        double lh = Math.Max(32, WidgetLogicalHeight);
        if (Math.Abs(planetImage.Width - lw) > 0.5 || Math.Abs(planetImage.Height - lh) > 0.5)
        {
            planetImage.Width = lw;
            planetImage.Height = lh;
            if (!petTransitionActive && !stealthTransitionActive)
            {
                planetRenderer.UpdateConfig(redesignedParams, redesignedLightTheme, privacy.EarthTextureQuality, privacy.EarthRealSolarSync, lw, lh);
                if (!ReferenceEquals(planetImage.Source, planetRenderer.Bitmap))
                    planetImage.Source = planetRenderer.Bitmap;
            }
        }
        bool allowPresent = (!isDragging && !settingsWindowDragging) || !desktopSource.UploadedAtlasThisFrame;
        planetRenderer.StepAndRender(now, dt, speed, op, isDragging && dragMoved, allowPresent);
    }
}
