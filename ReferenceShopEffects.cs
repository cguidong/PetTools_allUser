using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using OffWorkWidget;
using Windows.Foundation;
using Windows.UI;

namespace OffWorkWidget.WinUI;

public sealed partial class MainWindow
{
    const int GroundBinCount = 56;
    static readonly double[] GroundAccumWeights = { .25, .60, 1.0, .60, .25 };
    readonly List<ReferenceParticle> referenceParticles = new();
    readonly List<ReferenceParticle> settledParticles = new();
    readonly List<(Ellipse Shape, CompositeTransform Transform, double X, double Y, double At)> referenceRipples = new();
    readonly Stack<(Ellipse Shape, CompositeTransform Transform)> referenceRipplePool = new();
    SolidColorBrush? referenceRippleLightBrush, referenceRippleDarkBrush;
    readonly double[] groundHeight = new double[GroundBinCount];
    readonly double[] waterFlux = new double[GroundBinCount - 1];
    Path? groundShape;
    PathFigure? groundOutline;
    int referenceEffect;
    EffectParameters referenceParameters;
    double referenceFrame, referenceNextFrame, groundFrame;
    Point previousReferencePointer;
    bool referencePointerInside, referenceLight;

    sealed class ReferenceParticle(Image image, CompositeTransform motion, string sprite, double phase, double homeX, double homeY)
    {
        internal readonly Image Image = image;
        internal readonly CompositeTransform Motion = motion;
        internal readonly string Sprite = sprite;
        internal readonly double Phase = phase, HomeX = homeX, HomeY = homeY;
        internal double X = homeX, Y = homeY, Vx, Vy, LandedAt, LandedOpacity;
        internal bool Lifted;
    }

    static bool UsesReferenceRenderer(int effect) => effect is 3 or 5 or 7 or 10 or 14 or 19 or 21;

    BitmapImage ReferenceSprite(string name, bool light)
    {
        if (light && name is not ("maple-red" or "maple-amber" or "ginkgo")) name += "-day";
        if (!ambientSprites.TryGetValue(name, out var image))
            ambientSprites[name] = image = new BitmapImage(new Uri("ms-appx:///assets/shop-effects/" + name + ".png"));
        return image;
    }

    void StartReferenceEffect(int effect, EffectParameters parameters, double width, double height)
    {
        if (referenceEffect == effect) return;
        referenceEffect = effect;
        referenceParameters = parameters;
        referenceLight = UsesDayEffectPalette();
        referenceFrame = elapsed.Elapsed.TotalSeconds;
        groundFrame = 0;
        if (effect is 3 or 10)
        {
            groundOutline = new PathFigure { IsClosed = true, IsFilled = true };
            groundOutline.Segments.Add(new LineSegment());
            for (int i = 1; i < GroundBinCount; i++) groundOutline.Segments.Add(new QuadraticBezierSegment());
            groundOutline.Segments.Add(new LineSegment());
            var geometry = new PathGeometry();
            geometry.Figures.Add(groundOutline);
            groundShape = new Path { Data = geometry, IsHitTestVisible = false };
            SetGroundPalette();
            ambientEffects.Children.Insert(0, groundShape);
        }
        int count = parameters.Count;
        for (int i = 0; i < count; i++)
            referenceParticles.Add(NewReferenceParticle(width, height, initial: true));
        CompositionTarget.Rendering += ProtectEffectFrame(RenderReferenceEffect);
    }

    void StopReferenceEffect()
    {
        if (referenceEffect == 0) return;
        CompositionTarget.Rendering -= ProtectEffectFrame(RenderReferenceEffect);
        referenceEffect = 0;
        referenceParticles.Clear();
        settledParticles.Clear();
        referenceRipples.Clear();
        referenceRipplePool.Clear();
        Array.Clear(groundHeight);
        Array.Clear(waterFlux);
        groundShape = null;
        groundOutline = null;
        referencePointerInside = false;
    }

    ReferenceParticle NewReferenceParticle(double width, double height, bool initial)
    {
        double variant = Random.Shared.NextDouble();
        string sprite = referenceEffect switch
        {
            3 => variant < .42 ? "snow-soft" : "snow-crystal",
            5 => variant < .34 ? "maple-red" : variant < .70 ? "maple-amber" : "ginkgo",
            7 => variant < .5 ? "sakura-pink" : "sakura-pale",
            10 => "rain-drop",
            14 => variant < .23 ? "gold-glint" : "gold-flake",
            21 => "origami",
            _ => variant < .5 ? "dust-blue" : "dust-violet"
        };
        bool magnetic = referenceEffect == 19;
        double size = (magnetic ? 5 + variant * 6 : referenceEffect == 10 ? 13 + variant * 9 :
            referenceEffect == 3 ? 7 + variant * 8 : referenceEffect is >= 20 ? 23 + variant * 14 : 13 + variant * 8) * referenceParameters.Size;
        var motion = new CompositeTransform();
        var image = new Image
        {
            Width = size, Height = size, Source = ReferenceSprite(sprite, referenceLight),
            RenderTransformOrigin = new Point(.5, .5), RenderTransform = motion, IsHitTestVisible = false, Opacity = 0
        };
        double x = width * (.05 + Random.Shared.NextDouble() * .90);
        double y = initial || magnetic ? height * Random.Shared.NextDouble() : -size * (.5 + Random.Shared.NextDouble() * 3);
        var p = new ReferenceParticle(image, motion, sprite, variant * Math.Tau, x, y)
        {
            Vy = referenceEffect == 10 ? 140 + variant * 100 : 17 + variant * 24,
            Vx = referenceEffect == 10 ? 15 + referenceParameters.Wind * 32 : 0
        };
        PlaceReferenceParticle(p);
        ambientEffects.Children.Add(image);
        return p;
    }

    static void PlaceReferenceParticle(ReferenceParticle p)
    {
        p.Motion.TranslateX = p.X - p.Image.Width / 2;
        p.Motion.TranslateY = p.Y - p.Image.Height / 2;
    }

    void RenderReferenceEffect(object? sender, object args)
    {
        if (windowSleepPaused || minimalIdleActive) return;
        if (disposed || exiting || !uiSettings.AnimationsEnabled || !IsWindowVisible(hwnd) || IsIconic(hwnd))
        {
            ClearAmbientShopEffects();
            return;
        }

        if (layoutTransitionActive || IsScalePreviewAnimating || windowSleepPaused)
        {
            referenceFrame = elapsed.Elapsed.TotalSeconds;
            referenceNextFrame = referenceFrame;
            return;
        }
        double now = elapsed.Elapsed.TotalSeconds;
        bool activeDrag = isDragging && dragMoved;
        double interval = GetAdaptiveEffectFrameInterval(isHeavySoftware3D: false, activeDrag, out int targetFps);
        if (now + GetAdaptiveEffectPacingTolerance(interval) < referenceNextFrame) return;
        double dt = EffectFrameRatePolicy.ComputeSafeDeltaTime(now - referenceFrame, desktopSource?.ExactDisplayRefreshHz ?? 60.0, .045);
        referenceFrame = now;
        referenceNextFrame = Math.Max(referenceNextFrame + interval, now + interval * 0.5);
        long frameWorkStart = StartAdaptiveEffectFrameSample();

        double width = surface.Width / PhysicalScale, height = surface.Height / PhysicalScale;
        if (width < 32 || height < 32) return;
        Point pointer = default;
        bool inside = !isDragging && !settingsWindowDragging && TryGetHoverPoint(out pointer);
        pointer = new Point(pointer.X / PhysicalScale, pointer.Y / PhysicalScale);
        inside &= pointer.X >= 0 && pointer.Y >= 0 && pointer.X <= width && pointer.Y <= height;
        double wind = inside && referencePointerInside ? Math.Clamp((pointer.X - previousReferencePointer.X) / dt, -650, 650) : 0;
        previousReferencePointer = pointer;
        referencePointerInside = inside;
        var (dragVx, dragVy, gatherX, gatherY, gatherBlend) = SampleDragFollow(dt, width, height);
        double dragSpeed = Math.Sqrt(dragVx * dragVx + dragVy * dragVy);
        double dragStrength = gatherBlend * Math.Clamp(dragSpeed / 260.0 + 0.35, 0, 1);

        bool light = UsesDayEffectPalette();
        if (light != referenceLight)
        {
            referenceLight = light;
            foreach (var p in referenceParticles) p.Image.Source = ReferenceSprite(p.Sprite, light);
            foreach (var p in settledParticles) p.Image.Source = ReferenceSprite(p.Sprite, light);
            SetGroundPalette();
        }
        if (referenceEffect == 19)
        {
            foreach (var p in referenceParticles) MoveMagneticDust(p, pointer, inside, now, dt, width, height);
            RecordAdaptiveEffectFrameCost(frameWorkStart, isHeavySoftware3D: false, targetFps, activeDrag);
            return;
        }

        if (referenceEffect >= 20)
        {
            foreach (var p in referenceParticles) MoveAirborne(p, pointer, inside, wind, dragVx, dragVy, dragStrength, gatherX, gatherY, now, dt, width, height);
            RecordAdaptiveEffectFrameCost(frameWorkStart, isHeavySoftware3D: false, targetFps, activeDrag);
            return;
        }

        UpdateSettledParticles(pointer, inside, wind, width, height, now);
        if (groundShape != null) UpdateGroundField(pointer, inside, wind, width, height, dt, now);
        double speed = referenceParameters.Speed, opacity = referenceParameters.Opacity / 100d;
        for (int i = referenceParticles.Count - 1; i >= 0; i--)
        {
            var p = referenceParticles[i];
            if (p.Lifted)
            {
                double airDrag = Math.Exp(-dt * 1.4);
                p.Vx *= airDrag;
                p.Vy += 155 * dt;
                p.X += p.Vx * dt;
                p.Y += p.Vy * dt;
                if (p.X < -p.Image.Width || p.X > width + p.Image.Width || p.Y < -p.Image.Height * 2)
                {
                    ambientEffects.Children.Remove(p.Image);
                    referenceParticles.RemoveAt(i);
                    continue;
                }
            }
            else
            {
                double sway = Math.Sin(now * 1.9 + p.Phase) * (referenceEffect == 10 ? 0 : 11);
                if (inside && Math.Abs(p.X - pointer.X) < 22 && Math.Abs(p.Y - pointer.Y) < 30)
                {
                    if (referenceEffect == 10 && p.Y <= pointer.Y + 7)
                        sway += p.X < pointer.X ? -110 : 110;
                    else if (referenceEffect != 10)
                        sway += wind * .32;
                }
                double normalWeight = 1.0 - dragStrength * 0.42;
                double gatherPull = dragStrength * 0.46;
                double ringFrac = (p.Phase * 0.61803398875) % 1.0;
                double spreadX = 34 + ringFrac * Math.Min(92, width * 0.34);
                double spreadY = 24 + ((p.Phase * 0.38196601125) % 1.0) * Math.Min(58, height * 0.36);
                double angle = p.Phase * 3.7 + now * (0.45 + ringFrac * 0.35);
                double targetX = Math.Clamp(gatherX + Math.Cos(angle) * spreadX, 8, Math.Max(8, width - 8));
                double targetY = Math.Clamp(gatherY + Math.Sin(angle) * spreadY, 8, Math.Max(8, height - 10));
                double rx = p.X - gatherX, ry = p.Y - gatherY;
                double dist = Math.Sqrt(rx * rx + ry * ry);
                double push = dragStrength > 0.02 && dist > 0.5 && dist < 30 ? (30 - dist) * 1.4 * dragStrength / dist : 0;
                p.X += ((p.Vx + sway + referenceParameters.Wind * 14) * speed * normalWeight + dragVx * 0.05 + (targetX - p.X) * gatherPull + rx * push) * dt;
                p.Y += (p.Vy * speed * normalWeight + dragVy * 0.05 + (targetY - p.Y) * gatherPull + ry * push) * dt;
                if (dragStrength > 0.05) p.Y = Math.Max(-p.Image.Height * 0.5, p.Y);
            }
            if (p.X < -p.Image.Width) p.X = width + p.Image.Width;
            if (p.X > width + p.Image.Width) p.X = -p.Image.Width;
            p.Motion.Rotation = referenceEffect == 10 ? -14 :
                Math.Sin(now * 2.2 * speed + p.Phase) * (referenceEffect == 14 ? 88 : 34);
            p.Motion.ScaleX = referenceEffect is 5 or 7 or 14 ? .3 + .7 * Math.Abs(Math.Sin(now * 2 * speed + p.Phase)) : 1;
            p.Image.Opacity = opacity * (referenceEffect == 10 ? (referenceLight ? .95 : .73) : .83) *
                Math.Clamp((p.Y + p.Image.Height / 3) / Math.Max(1, p.Image.Height), 0, 1);

            double floor = height - 3 - p.Image.Height * .2;
            if (groundShape != null) floor -= groundHeight[GroundIndex(p.X, width)];
            if (p.Y < floor || p.Lifted && p.Vy < 0)
            {
                PlaceReferenceParticle(p);
                continue;
            }

            bool wasLifted = p.Lifted;
            p.Y = floor;
            PlaceReferenceParticle(p);
            if (groundShape != null)
            {
                int bin = GroundIndex(p.X, width);
                double maxH = referenceEffect == 3 ? height * .085 : Math.Min(13, height * .055);
                double amt = referenceEffect == 3 ? .42 : .20;
                for (int offset = -2; offset <= 2; offset++)
                {
                    int idx = bin + offset;
                    if (idx >= 0 && idx < GroundBinCount)
                        groundHeight[idx] = Math.Min(maxH, groundHeight[idx] + amt * GroundAccumWeights[offset + 2]);
                }
                if (referenceEffect == 10) AddReferenceRipple(p.X, floor, now);
                if (wasLifted)
                {
                    ambientEffects.Children.Remove(p.Image);
                    referenceParticles.RemoveAt(i);
                }
                else
                {
                    // Reuse existing XAML Image & CompositeTransform in-place (zero allocation / zero visual tree churn)
                    double v = Random.Shared.NextDouble();
                    p.X = width * (.05 + Random.Shared.NextDouble() * .90);
                    p.Y = -p.Image.Height * (.5 + Random.Shared.NextDouble() * 3);
                    p.Vy = referenceEffect == 10 ? 140 + v * 100 : 17 + v * 24;
                    p.Vx = referenceEffect == 10 ? 15 + referenceParameters.Wind * 32 : 0;
                    p.Lifted = false;
                    p.Image.Opacity = 0;
                    PlaceReferenceParticle(p);
                }
            }
            else
            {
                p.LandedAt = now;
                p.LandedOpacity = p.Image.Opacity;
                p.Lifted = false;
                settledParticles.Add(p);
                if (wasLifted) referenceParticles.RemoveAt(i);
                else referenceParticles[i] = NewReferenceParticle(width, height, initial: false);
            }
        }
        UpdateReferenceRipples(now, opacity);
        RecordAdaptiveEffectFrameCost(frameWorkStart, isHeavySoftware3D: false, targetFps, activeDrag);
    }

    void MoveAirborne(ReferenceParticle p, Point pointer, bool inside, double wind, double dragVx, double dragVy, double dragStrength, double gatherX, double gatherY, double now, double dt, double width, double height)
    {
        double speed = referenceParameters.Speed;
        double dx = p.X - pointer.X, dy = p.Y - pointer.Y;
        double distance = Math.Max(1, Math.Sqrt(dx * dx + dy * dy));
        double force = inside ? Math.Max(0, 1 - distance / 55) : 0;
        p.Vx = (p.Vx + wind * force * .42 * dt) * Math.Exp(-dt * 2);
        p.Vy = (p.Vy - Math.Abs(wind) * force * .33 * dt) * Math.Exp(-dt * 2);
        double direction = p.Phase < Math.PI ? 1 : -1;
        double normalWeight = 1.0 - dragStrength * 0.42;
        double gatherPull = dragStrength * 0.42;
        double ringFrac = (p.Phase * 0.61803398875) % 1.0;
        double spreadX = 38 + ringFrac * Math.Min(96, width * 0.36);
        double spreadY = 26 + ((p.Phase * 0.38196601125) % 1.0) * Math.Min(60, height * 0.36);
        double angle = p.Phase * 3.7 + now * (0.45 + ringFrac * 0.35);
        double targetX = Math.Clamp(gatherX + Math.Cos(angle) * spreadX, 8, Math.Max(8, width - 8));
        double targetY = Math.Clamp(gatherY + Math.Sin(angle) * spreadY, 8, Math.Max(8, height - 10));
        double rx = p.X - gatherX, ry = p.Y - gatherY;
        double dist = Math.Sqrt(rx * rx + ry * ry);
        double push = dragStrength > 0.02 && dist > 0.5 && dist < 32 ? (32 - dist) * 1.3 * dragStrength / dist : 0;
        p.X += ((24 * direction + Math.Sin(now * 2 + p.Phase) * 13 + p.Vx +
            referenceParameters.Wind * 15) * speed * normalWeight + dragVx * 0.05 + (targetX - p.X) * gatherPull + rx * push) * dt;
        p.Y += ((-4 + p.Vy +
            Math.Sin(now * 2.5 * speed + p.Phase) * 9) * speed * normalWeight + dragVy * 0.05 + (targetY - p.Y) * gatherPull + ry * push) * dt;
        double margin = p.Image.Width * .55;
        if (p.X < -margin) p.X = width + margin;
        if (p.X > width + margin) p.X = -margin;
        if (p.Y < -margin) p.Y = height * .7;
        if (p.Y > height + margin) p.Y = -margin;
        double wave = Math.Sin(now * 5.5 * speed + p.Phase);
        p.Motion.ScaleX = .55 + Math.Abs(wave) * .45;
        p.Motion.Rotation = Math.Sin(now * 1.8 * speed + p.Phase) * 17 + Math.Clamp(p.Vx / 4, -23, 23);
        p.Image.Opacity = referenceParameters.Opacity / 100d *
            Math.Clamp(Math.Min(p.X + margin, width + margin - p.X) / margin, 0, 1) *
            Math.Clamp(Math.Min(p.Y + margin, height + margin - p.Y) / margin, 0, 1);
        PlaceReferenceParticle(p);
    }

    void MoveMagneticDust(ReferenceParticle p, Point pointer, bool inside, double now, double dt, double width, double height)
    {
        double speed = referenceParameters.Speed;
        double flow = Math.Sin(p.Y * .018 + now * .55) * 1.4 + Math.Cos(p.X * .014 - now * .45) * 1.2 + p.Phase;
        double ax = Math.Cos(flow) * 18 + referenceParameters.Wind * 26;
        double ay = Math.Sin(flow) * 16;
        if (inside || referenceEffect == 19)
        {
            double dx = (inside ? pointer.X : width * .5) - p.X;
            double dy = (inside ? pointer.Y : height * .5) - p.Y;
            double dist = Math.Max(1, Math.Sqrt(dx * dx + dy * dy));
            double radius = (referenceEffect == 19 ? 14 + p.Phase * 4 : 12 + p.Phase * 3.2) * referenceParameters.Size;
            double pull = (dist - radius) * (referenceEffect == 19 ? 5.2 : 3.8);
            double spin = (referenceEffect == 19 ? 112 : 42) * Math.Min(1.4, 48 / (dist + 18));
            ax += (dx * pull - dy * spin) / dist;
            ay += (dy * pull + dx * spin) / dist;
        }
        else
        {
            ax += (Math.Clamp(p.HomeX, 4, width - 4) - p.X) * .45;
            ay += (Math.Clamp(p.HomeY, 4, height - 4) - p.Y) * .45;
        }

        double damping = Math.Pow(inside ? .08 : .28, dt);
        p.Vx = (p.Vx + ax * speed * dt) * damping;
        p.Vy = (p.Vy + ay * speed * dt) * damping;
        double velocity = Math.Sqrt(p.Vx * p.Vx + p.Vy * p.Vy);
        double max = (inside ? 185 : 48) * speed;
        if (velocity > max) { p.Vx *= max / velocity; p.Vy *= max / velocity; }
        p.X = Math.Clamp(p.X + p.Vx * dt, 4, width - 4);
        p.Y = Math.Clamp(p.Y + p.Vy * dt, 4, height - 4);
        double typing = elapsed.ElapsedMilliseconds - lastActivityBreath < 280 ? .14 : 0;
        p.Image.Opacity = Math.Min(1, (.58 + .36 * Math.Sin(now * 2.4 * speed + p.Phase) + typing) * referenceParameters.Opacity / 100);
        p.Motion.Rotation = Math.Atan2(p.Vy, p.Vx) * 180 / Math.PI;
        p.Motion.ScaleX = 1 + Math.Min(1.1, velocity / 100);
        PlaceReferenceParticle(p);
    }

    void UpdateSettledParticles(Point pointer, bool inside, double wind, double width, double height, double now)
    {
        int limit = referenceEffect == 5 ? 28 : referenceEffect == 14 ? 32 : 38;
        double baseOpacity = referenceParameters.Opacity / 100d;
        for (int i = settledParticles.Count - 1; i >= 0; i--)
        {
            var p = settledParticles[i];
            if (inside && Math.Abs(wind) > 35 && pointer.Y > height - 36 &&
                Math.Abs(pointer.X - p.X) < 28 && Math.Abs(pointer.Y - p.Y) < 28)
            {
                settledParticles.RemoveAt(i);
                p.Vx = Math.Clamp(wind * .22, -260, 260);
                p.Vy = -52 - Random.Shared.NextDouble() * 36;
                p.Lifted = true;
                referenceParticles.Add(p);
                continue;
            }
            double fade = i < settledParticles.Count - limit ? Math.Max(0, 1 - (now - settledParticles[i + limit].LandedAt) * 2.4) : 1;
            if (fade <= 0)
            {
                settledParticles.RemoveAt(i);
                ambientEffects.Children.Remove(p.Image);
                continue;
            }
            double nextX = Math.Clamp(p.X, 1, width - 1);
            double nextY = height - 3 - p.Image.Height * .2;
            if (Math.Abs(nextX - p.X) > 0.25 || Math.Abs(nextY - p.Y) > 0.25)
            {
                p.X = nextX;
                p.Y = nextY;
                PlaceReferenceParticle(p);
            }
            double nextOpacity = fade * baseOpacity *
                (referenceEffect == 14 ? .68 + .15 * Math.Sin(now * 3 + p.Phase) : .82);
            if (Math.Abs(p.Image.Opacity - nextOpacity) > 0.008)
                p.Image.Opacity = nextOpacity;
        }
    }

    static int GroundIndex(double x, double width) => Math.Clamp((int)(x / width * (GroundBinCount - 1)), 0, GroundBinCount - 1);

    void SetGroundPalette()
    {
        if (groundShape == null) return;
        bool snow = referenceEffect == 3;
        var fill = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        fill.GradientStops.Add(new GradientStop
        {
            Offset = 0, Color = snow
                ? (referenceLight ? Color.FromArgb(222, 176, 220, 248) : Color.FromArgb(215, 219, 242, 255))
                : (referenceLight ? Color.FromArgb(184, 41, 144, 189) : Color.FromArgb(174, 153, 217, 248))
        });
        fill.GradientStops.Add(new GradientStop
        {
            Offset = 1, Color = snow
                ? (referenceLight ? Color.FromArgb(172, 118, 182, 224) : Color.FromArgb(151, 136, 192, 225))
                : (referenceLight ? Color.FromArgb(72, 73, 156, 194) : Color.FromArgb(74, 63, 133, 184))
        });
        groundShape.Fill = fill;
        groundShape.Opacity = referenceParameters.Opacity / 100d;
    }

    void UpdateGroundField(Point pointer, bool inside, double wind, double width, double height, double dt, double now)
    {
        bool isSnow = referenceEffect == 3;
        double maxH = isSnow ? height * .10 : Math.Min(14, height * .06);
        bool interacted = false;

        if (inside && isSnow && pointer.Y > height - 42 && Math.Abs(wind) > 10)
        {
            int center = GroundIndex(pointer.X, width);
            int dir = wind >= 0 ? 1 : -1;
            double power = Math.Clamp(Math.Abs(wind) / 140.0, 0.45, 2.8);
            double totalShoveled = 0;

            for (int i = Math.Max(0, center - 5); i <= Math.Min(GroundBinCount - 1, center + 5); i++)
            {
                double falloff = 1.0 - Math.Abs(i - center) / 6.0;
                double carved = Math.Min(groundHeight[i], dt * 88.0 * power * falloff);
                if (carved <= 0.001) continue;
                groundHeight[i] -= carved;
                totalShoveled += carved;

                // Push ~45% of carved snow into a mound ahead of the shovel; ~55% is flung/cleared away.
                int dest = center + dir * (5 + Math.Abs(i - center) / 2);
                if (dest >= 0 && dest < GroundBinCount)
                {
                    double room = Math.Max(0, maxH * 1.9 - groundHeight[dest]);
                    groundHeight[dest] += Math.Min(room, carved * 0.45);
                }
            }

            if (totalShoveled > 0.25)
            {
                interacted = true;
                // Kick up flying snow spray particles with gravity & air drag
                int sprayLimit = referenceParameters.Count + 28;
                int sprayCount = Math.Min(3, Math.Max(1, (int)(totalShoveled * 0.6)));
                for (int s = 0; s < sprayCount && referenceParticles.Count < sprayLimit; s++)
                {
                    var puff = NewReferenceParticle(width, height, initial: false);
                    puff.Lifted = true;
                    puff.X = Math.Clamp(pointer.X + (Random.Shared.NextDouble() - 0.5) * 18, 4, width - 4);
                    puff.Y = Math.Max(8, height - groundHeight[center] - 4 - Random.Shared.NextDouble() * 6);
                    puff.Vx = wind * (0.38 + Random.Shared.NextDouble() * 0.35) + (Random.Shared.NextDouble() - 0.5) * 55;
                    puff.Vy = -(65 + Random.Shared.NextDouble() * 95) * Math.Min(1.6, power);
                    puff.Image.Opacity = (referenceParameters.Opacity / 100d) * 0.9;
                    PlaceReferenceParticle(puff);
                    referenceParticles.Add(puff);
                }
            }
        }
        else if (inside && !isSnow && pointer.Y > height - 27 && Math.Abs(wind) > 30)
        {
            int center = GroundIndex(pointer.X, width);
            for (int i = Math.Max(0, center - 4); i <= Math.Min(GroundBinCount - 1, center + 4); i++)
            {
                int destination = Math.Clamp(i + (wind > 0 ? 6 : -6), 0, GroundBinCount - 1);
                double room = Math.Max(0, maxH * 1.15 - groundHeight[destination]);
                double transfer = Math.Min(room, Math.Min(groundHeight[i], dt * 22 * (1 - Math.Abs(i - center) / 5d)));
                groundHeight[i] -= transfer;
                groundHeight[destination] += transfer;
                if (transfer > 0.01) interacted = true;
            }
        }

        // Volume-conserving, CFL-stable solver: snow holds a natural angle of repose so shoveled trenches stay sculpted.
        if (isSnow)
        {
            for (int i = 0; i < GroundBinCount - 1; i++)
            {
                double difference = groundHeight[i] - groundHeight[i + 1];
                double flow = Math.CopySign(Math.Max(0, Math.Abs(difference) - 1.15) * dt * 2.2, difference);
                double moved = Math.Clamp(flow, -groundHeight[i + 1] * .4, groundHeight[i] * .4);
                groundHeight[i] -= moved;
                groundHeight[i + 1] += moved;
            }
        }
        else
        {
            const int subSteps = 5;
            double subDt = Math.Min(.016, dt) / subSteps;
            double damp = Math.Pow(.16, subDt);
            double diffGain = Math.Min(.28, subDt * 18);
            for (int step = 0; step < subSteps; step++)
            {
                for (int i = 0; i < GroundBinCount - 1; i++)
                {
                    double difference = groundHeight[i] - groundHeight[i + 1];
                    waterFlux[i] = (waterFlux[i] + difference * 115 * subDt) * damp;
                    double flux = waterFlux[i] * subDt + difference * diffGain;
                    double moved = Math.Clamp(flux, -groundHeight[i + 1] * .45, groundHeight[i] * .45);
                    groundHeight[i] -= moved;
                    groundHeight[i + 1] += moved;
                }
            }
        }
        if ((now - groundFrame < (interacted ? 1d / 45 : 1d / 30)) || groundShape == null) return;
        groundFrame = now;
        if (groundOutline == null) return;
        groundOutline.StartPoint = new Point(0, height);
        double spacing = width / (GroundBinCount - 1);
        double previousY = Math.Clamp(height - groundHeight[0], 0, height);
        ((LineSegment)groundOutline.Segments[0]).Point = new Point(0, previousY);
        for (int i = 1; i < GroundBinCount; i++)
        {
            double y = Math.Clamp(height - groundHeight[i], 0, height);
            var segment = (QuadraticBezierSegment)groundOutline.Segments[i];
            segment.Point1 = new Point((i - .5) * spacing, previousY);
            segment.Point2 = new Point(i * spacing, y);
            previousY = y;
        }
        ((LineSegment)groundOutline.Segments[GroundBinCount]).Point = new Point(width, height);
    }

    void AddReferenceRipple(double x, double y, double now)
    {
        if (referenceRipples.Count >= 14) return;
        var brush = referenceLight
            ? (referenceRippleLightBrush ??= new SolidColorBrush(Color.FromArgb(255, 16, 102, 162)))
            : (referenceRippleDarkBrush ??= new SolidColorBrush(Color.FromArgb(255, 161, 218, 247)));
        double strokeW = referenceLight ? 1.15 : .8;
        Ellipse ring;
        CompositeTransform tx;
        if (referenceRipplePool.Count > 0)
        {
            (ring, tx) = referenceRipplePool.Pop();
            ring.Opacity = 0;
            ring.Stroke = brush;
            ring.StrokeThickness = strokeW;
            ring.Visibility = Visibility.Visible;
        }
        else
        {
            tx = new CompositeTransform();
            ring = new Ellipse
            {
                Width = 26, Height = 6.5,
                Stroke = brush, StrokeThickness = strokeW,
                RenderTransformOrigin = new Point(.5, .5),
                RenderTransform = tx,
                IsHitTestVisible = false
            };
            ambientEffects.Children.Add(ring);
        }
        tx.TranslateX = x - 13.0;
        tx.TranslateY = y - 3.25;
        tx.ScaleX = tx.ScaleY = 3.0 / 26.0;
        referenceRipples.Add((ring, tx, x, y, now));
    }

    void UpdateReferenceRipples(double now, double opacity)
    {
        for (int i = referenceRipples.Count - 1; i >= 0; i--)
        {
            var (shape, tx, x, y, at) = referenceRipples[i];
            double t = (now - at) / .64;
            if (t >= 1)
            {
                shape.Visibility = Visibility.Collapsed;
                referenceRipplePool.Push((shape, tx));
                referenceRipples.RemoveAt(i);
                continue;
            }
            double scale = (3.0 + 23.0 * t) / 26.0;
            tx.ScaleX = scale;
            tx.ScaleY = scale;
            tx.TranslateX = x - 13.0;
            tx.TranslateY = y - 3.25;
            shape.Opacity = opacity * (1 - t) * (referenceLight ? .88 : .64);
        }
    }
}
