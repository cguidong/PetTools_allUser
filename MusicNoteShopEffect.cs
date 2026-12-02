#nullable enable
using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OffWorkWidget;
using Windows.Foundation;
using Windows.UI;

namespace OffWorkWidget.WinUI;

public sealed partial class MainWindow
{
    const int MusicNoteShopEffect = 24;
    const int MusicBarCount = AudioSpectrumMonitor.BandCount;
    const double MusicBarBaseHeight = 48.0;
    static readonly string[] MusicNoteGlyphs = { "♪", "♫", "♩", "♬" };
    FontFamily? musicSymbolFont;

    sealed class MusicNoteParticle
    {
        internal required TextBlock Text;
        internal required TranslateTransform Move;
        internal required SolidColorBrush ForegroundBrush;
        internal double X, Y, Vx, Vy, Alpha, Size, Hue;
    }

    AudioSpectrumMonitor? musicAudioMonitor;
    readonly List<Border> musicBars = new(MusicBarCount);
    readonly List<ScaleTransform> musicBarScales = new(MusicBarCount);
    double musicLastLayoutW = -1, musicLastLayoutH = -1;
    readonly List<MusicNoteParticle> musicNotes = new();
    readonly Stack<MusicNoteParticle> musicNotePool = new();
    readonly float[] musicRawBands = new float[MusicBarCount];
    readonly double[] musicSmoothBands = new double[MusicBarCount];
    readonly double[] musicTypingPeaks = new double[MusicBarCount];
    double musicTypingEnergy;
    double musicTypingWavePhase;
    EffectParameters musicParameters;
    double musicLastFrame, musicNextFrame, musicSpawnCooldown;
    bool musicActive, musicLastLightTheme;

    double musicLastOpacity = -1;

    void StartMusicNoteEffect(EffectParameters parameters, double width, double height)
    {
        musicParameters = parameters;
        bool lightTheme = UsesDayEffectPalette();
        if (musicActive)
        {
            while (musicNotes.Count > parameters.Count)
            {
                int last = musicNotes.Count - 1;
                ambientEffects.Children.Remove(musicNotes[last].Text);
                musicNotes.RemoveAt(last);
            }
            if (lightTheme != musicLastLightTheme || Math.Abs(parameters.Opacity - musicLastOpacity) > 0.5)
                ApplyMusicBarPalette(lightTheme);
            LayoutMusicBars(width, height);
            return;
        }

        musicActive = true;
        musicLastLightTheme = lightTheme;
        musicSpawnCooldown = 0;
        Array.Clear(musicSmoothBands);
        Array.Clear(musicTypingPeaks);
        musicTypingEnergy = 0;

        musicAudioMonitor = new AudioSpectrumMonitor();
        musicAudioMonitor.Start();

        musicBars.Clear();
        musicBarScales.Clear();
        musicLastLayoutW = musicLastLayoutH = -1;
        for (int i = 0; i < MusicBarCount; i++)
        {
            var scaleTf = new ScaleTransform { ScaleX = 1, ScaleY = 3.0 / MusicBarBaseHeight };
            var bar = new Border
            {
                CornerRadius = new CornerRadius(2.5),
                Height = MusicBarBaseHeight,
                RenderTransformOrigin = new Point(0.5, 1.0),
                RenderTransform = scaleTf,
                IsHitTestVisible = false
            };
            musicBars.Add(bar);
            musicBarScales.Add(scaleTf);
            ambientEffects.Children.Add(bar);
        }
        ApplyMusicBarPalette(lightTheme);
        LayoutMusicBars(width, height);

        musicLastFrame = elapsed.Elapsed.TotalSeconds;
        musicNextFrame = musicLastFrame;
        CompositionTarget.Rendering += ProtectEffectFrame(AnimateMusicNoteEffect);
    }

    void NotifyMusicTypingImpulse(int keyCount)
    {
        if (!musicActive || keyCount <= 0) return;
        musicTypingEnergy = Math.Min(1.0, musicTypingEnergy + 0.15 * Math.Min(keyCount, 4));
        int center = Random.Shared.Next(MusicBarCount);
        double amp = Math.Clamp(0.32 + musicTypingEnergy * 0.62, 0.32, 0.96);
        for (int offset = -2; offset <= 2; offset++)
        {
            int idx = center + offset;
            if (idx < 0 || idx >= MusicBarCount) continue;
            double falloff = 1.0 - Math.Abs(offset) * 0.34;
            musicTypingPeaks[idx] = Math.Max(musicTypingPeaks[idx], amp * falloff);
        }
    }

    void StopMusicNoteEffect()
    {
        if (!musicActive && musicAudioMonitor == null && musicBars.Count == 0 && musicNotes.Count == 0 && musicNotePool.Count == 0) return;
        musicActive = false;
        CompositionTarget.Rendering -= ProtectEffectFrame(AnimateMusicNoteEffect);

        foreach (var bar in musicBars) ambientEffects.Children.Remove(bar);
        musicBars.Clear();
        musicBarScales.Clear();
        musicLastLayoutW = musicLastLayoutH = -1;

        foreach (var note in musicNotes) ambientEffects.Children.Remove(note.Text);
        musicNotes.Clear();
        foreach (var note in musicNotePool) ambientEffects.Children.Remove(note.Text);
        musicNotePool.Clear();

        musicAudioMonitor?.Dispose();
        musicAudioMonitor = null;
    }

    void SyncMusicMonitorSleepState(bool pause)
    {
        if (!musicActive) return;
        if (pause)
        {
            musicAudioMonitor?.Dispose();
            musicAudioMonitor = null;
        }
        else if (musicAudioMonitor == null)
        {
            musicAudioMonitor = new AudioSpectrumMonitor();
            musicAudioMonitor.Start();
        }
    }

    void ApplyMusicBarPalette(bool lightTheme)
    {
        musicLastLightTheme = lightTheme;
        musicLastOpacity = musicParameters.Opacity;
        double opacity = musicParameters.Opacity / 100.0;
        for (int i = 0; i < musicBars.Count; i++)
        {
            double hue = 185.0 + (i / (double)Math.Max(1, MusicBarCount - 1)) * 145.0;
            Color topCol = HslToColor(hue, lightTheme ? 0.82 : 0.95, lightTheme ? 0.48 : 0.74, (byte)Math.Round(235 * opacity));
            Color botCol = HslToColor(hue, lightTheme ? 0.78 : 0.85, lightTheme ? 0.55 : 0.52, (byte)Math.Round(60 * opacity));
            var grad = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            grad.GradientStops.Add(new GradientStop { Color = topCol, Offset = 0 });
            grad.GradientStops.Add(new GradientStop { Color = botCol, Offset = 1 });
            musicBars[i].Background = grad;
        }
    }

    void LayoutMusicBars(double width, double height)
    {
        if (musicBars.Count == 0) return;
        musicLastLayoutW = width;
        musicLastLayoutH = height;
        double padX = Math.Clamp(width * 0.08, 16, 28);
        double areaW = Math.Max(40, width - padX * 2);
        double slotW = areaW / MusicBarCount;
        double barW = Math.Max(3.2, slotW * 0.56);
        double topY = Math.Max(0, height - 6 - MusicBarBaseHeight);
        for (int i = 0; i < musicBars.Count; i++)
        {
            var bar = musicBars[i];
            bar.Width = barW;
            Canvas.SetLeft(bar, padX + i * slotW + (slotW - barW) * 0.5);
            Canvas.SetTop(bar, topY);
        }
    }

    void AnimateMusicNoteEffect(object? sender, object args)
    {
        if (windowSleepPaused || minimalIdleActive) return;
        if (disposed || exiting || !musicActive || !uiSettings.AnimationsEnabled || !IsWindowVisible(hwnd) || IsIconic(hwnd))
        {
            ClearAmbientShopEffects();
            return;
        }
        if (layoutTransitionActive || IsScalePreviewAnimating || windowSleepPaused)
        {
            musicLastFrame = elapsed.Elapsed.TotalSeconds;
            return;
        }

        double now = elapsed.Elapsed.TotalSeconds;
        bool activeDrag = isDragging && dragMoved;
        double frameInterval = GetAdaptiveEffectFrameInterval(isHeavySoftware3D: false, activeDrag, out int targetFps);
        if (now + GetAdaptiveEffectPacingTolerance(frameInterval) < musicNextFrame) return;
        double dt = EffectFrameRatePolicy.ComputeSafeDeltaTime(now - musicLastFrame, desktopSource?.ExactDisplayRefreshHz ?? 60.0, 0.05);
        musicLastFrame = now;
        musicNextFrame = Math.Max(musicNextFrame + frameInterval, now + frameInterval * 0.5);
        long frameWorkStart = StartAdaptiveEffectFrameSample();

        double width = surface.Width / PhysicalScale;
        double height = surface.Height / PhysicalScale;
        if (width < 32 || height < 32) return;

        bool lightTheme = UsesDayEffectPalette();
        if (lightTheme != musicLastLightTheme) ApplyMusicBarPalette(lightTheme);

        float low = 0, mid = 0, high = 0;
        bool hasAudio = false;
        musicAudioMonitor?.ReadSnapshot(musicRawBands, out low, out mid, out high, out hasAudio);

        double speedParam = musicParameters.Speed;
        double sizeParam = musicParameters.Size;
        double opacityParam = musicParameters.Opacity / 100.0;
        double maxBarH = Math.Min(42, height * 0.22) * sizeParam;

        if (Math.Abs(width - musicLastLayoutW) > 0.5 || Math.Abs(height - musicLastLayoutH) > 0.5)
            LayoutMusicBars(width, height);

        double padX = Math.Clamp(width * 0.08, 16, 28);
        double areaW = Math.Max(40, width - padX * 2);
        double slotW = areaW / MusicBarCount;

        Point pointer = default;
        bool inside = !isDragging && !settingsWindowDragging && TryGetHoverPoint(out pointer);
        pointer = new Point(pointer.X / PhysicalScale, pointer.Y / PhysicalScale);
        inside &= pointer.X >= 0 && pointer.Y >= 0 && pointer.X <= width && pointer.Y <= height;

        // Decay typing energy smoothly when silent; faster typing speeds up wave frequency & note cadence
        musicTypingEnergy *= Math.Exp(-dt * 2.3);
        if (musicTypingEnergy < 0.004) musicTypingEnergy = 0;
        double typingDecay = Math.Exp(-dt * 7.5);
        for (int i = 0; i < MusicBarCount; i++) musicTypingPeaks[i] *= typingDecay;
        bool typingActive = !hasAudio && musicTypingEnergy > 0.02;
        musicTypingWavePhase += dt * (1.7 + (typingActive ? musicTypingEnergy * 7.2 : 0.0));

        // 1. Update 20 bottom spectrum bars (live FFT when audio plays; keyboard typing rhythm when silent)
        for (int i = 0; i < MusicBarCount; i++)
        {
            double target;
            if (hasAudio)
            {
                float raw = musicRawBands[i];
                target = float.IsFinite(raw) ? Math.Clamp(raw, 0.04, 1.0) : 0.04;
            }
            else if (typingActive)
            {
                double wave = 0.06 + musicTypingEnergy * 0.24 * (0.5 + 0.5 * Math.Sin(musicTypingWavePhase + i * 0.55));
                target = Math.Clamp(Math.Max(wave, musicTypingPeaks[i]), 0.05, 0.96);
            }
            else
            {
                target = 0.045 + 0.03 * Math.Sin(musicTypingWavePhase + i * 0.45);
            }
            if (inside)
            {
                double barCenterX = padX + i * slotW + slotW * 0.5;
                double dx = Math.Abs(pointer.X - barCenterX);
                if (dx < 42)
                    target = Math.Max(target, (1.0 - dx / 42.0) * 0.55);
            }
            double baseLerp = hasAudio ? (target > musicSmoothBands[i] ? 0.56 : 0.22) : typingActive ? 0.32 : 0.14;
            // Frame-rate independent exponential smoothing (matches baseLerp at 60Hz across 1-200Hz).
            double lerp = 1.0 - Math.Pow(1.0 - baseLerp, Math.Max(0.001, dt) * 60.0);
            musicSmoothBands[i] += (target - musicSmoothBands[i]) * lerp;

            double bh = 3.0 + musicSmoothBands[i] * maxBarH;
            var bar = musicBars[i];
            musicBarScales[i].ScaleY = bh / MusicBarBaseHeight;
            bar.Opacity = opacityParam;
        }

        // Dynamic rate multiplier: audio FFT when playing; keyboard typing cadence when silent
        double safeLow = float.IsFinite(low) ? Math.Clamp(low, 0f, 1f) : 0.0;
        double safeMid = float.IsFinite(mid) ? Math.Clamp(mid, 0f, 1f) : 0.0;
        double safeHigh = float.IsFinite(high) ? Math.Clamp(high, 0f, 1f) : 0.0;
        double rate = hasAudio
            ? (0.55 + safeLow * 1.15 + safeMid * 0.80 + safeHigh * 0.70) * speedParam
            : (0.42 + musicTypingEnergy * 2.15) * speedParam;

        // 2. Spawn glowing musical notes from peak frequency bars (paused while actively dragging)
        musicSpawnCooldown -= dt;
        double countScale = 14.0 / Math.Max(4, musicParameters.Count);
        double spawnInterval = Math.Clamp((0.46 - rate * 0.14) * countScale, 0.035, 0.50);
        if (!isDragging && musicSpawnCooldown <= 0 && musicNotes.Count < musicParameters.Count)
        {
            int peakIdx = Random.Shared.Next(MusicBarCount);
            if (hasAudio || typingActive)
            {
                for (int i = 0; i < MusicBarCount; i++)
                    if (musicSmoothBands[i] > musicSmoothBands[peakIdx] && Random.Shared.NextDouble() < 0.72)
                        peakIdx = i;
            }
            double energy = musicSmoothBands[peakIdx];
            double silentChance = Math.Clamp(0.35 + (musicParameters.Count - 6) * 0.025, 0.35, 0.92);
            if ((hasAudio || typingActive) ? energy > 0.08 : Random.Shared.NextDouble() < silentChance)
            {
                double hue = 185.0 + (peakIdx / (double)(MusicBarCount - 1)) * 145.0;
                double fontSize = (11.5 + energy * 8.5) * sizeParam;
                Color noteColor = HslToColor(hue, lightTheme ? 0.82 : 0.95, lightTheme ? 0.42 : 0.82, 255);
                double startX = padX + peakIdx * slotW + slotW * 0.5 - fontSize * 0.35;
                double startY = Math.Max(10, height - 12 - energy * maxBarH - fontSize * 0.6);
                MusicNoteParticle note;
                if (musicNotePool.Count > 0)
                {
                    note = musicNotePool.Pop();
                    note.Text.Text = MusicNoteGlyphs[peakIdx % MusicNoteGlyphs.Length];
                    note.Text.FontSize = fontSize;
                    note.ForegroundBrush.Color = noteColor;
                    note.Text.Visibility = Visibility.Visible;
                }
                else
                {
                    var move = new TranslateTransform();
                    var fg = new SolidColorBrush(noteColor);
                    var text = new TextBlock
                    {
                        Text = MusicNoteGlyphs[peakIdx % MusicNoteGlyphs.Length],
                        FontSize = fontSize,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        FontFamily = musicSymbolFont ??= new FontFamily("Segoe UI Symbol"),
                        Foreground = fg,
                        IsHitTestVisible = false,
                        IsTextScaleFactorEnabled = false,
                        RenderTransform = move
                    };
                    ambientEffects.Children.Add(text);
                    note = new MusicNoteParticle { Text = text, Move = move, ForegroundBrush = fg };
                }
                note.X = startX;
                note.Y = startY;
                note.Vx = (Random.Shared.NextDouble() - 0.5) * 20.0 + musicParameters.Wind * 16.0;
                note.Vy = 26.0 + energy * 68.0;
                note.Alpha = 0.92;
                note.Size = fontSize;
                note.Hue = hue;
                note.Move.X = startX;
                note.Move.Y = startY;
                note.Text.Opacity = 0.92 * opacityParam;
                musicNotes.Add(note);
            }
            musicSpawnCooldown = spawnInterval;
        }

        // 3. Animate rising notes
        for (int i = musicNotes.Count - 1; i >= 0; i--)
        {
            var n = musicNotes[i];
            n.Y -= n.Vy * (0.55 + rate * 0.45) * dt;
            n.X += (n.Vx + musicParameters.Wind * 16.0) * dt;
            if (inside)
            {
                double dx = n.X - pointer.X, dy = n.Y - pointer.Y;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                if (dist > 1 && dist < 44)
                {
                    double push = (1.0 - dist / 44.0) * 72.0 * dt;
                    n.X += (dx / dist) * push;
                    n.Y += (dy / dist) * push;
                }
            }
            n.Alpha -= (0.48 + rate * 0.22) * dt;
            if (n.Alpha <= 0.03 || n.Y < 4 || n.X < -20 || n.X > width + 20)
            {
                if (musicNotePool.Count < 32)
                {
                    n.Text.Visibility = Visibility.Collapsed;
                    n.Text.Opacity = 0;
                    musicNotePool.Push(n);
                }
                else
                {
                    ambientEffects.Children.Remove(n.Text);
                }
                musicNotes.RemoveAt(i);
                continue;
            }
            n.Move.X = n.X;
            n.Move.Y = n.Y;
            n.Text.Opacity = Math.Clamp(n.Alpha, 0, 1) * opacityParam;
        }
        RecordAdaptiveEffectFrameCost(frameWorkStart, isHeavySoftware3D: false, targetFps, activeDrag);
    }

    static Color HslToColor(double hue, double sat, double light, byte alpha)
    {
        double h = ((hue % 360) + 360) % 360;
        double c = (1.0 - Math.Abs(2.0 * light - 1.0)) * sat;
        double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
        double m = light - c * 0.5;
        double r = 0, g = 0, b = 0;
        if (h < 60) { r = c; g = x; }
        else if (h < 120) { r = x; g = c; }
        else if (h < 180) { g = c; b = x; }
        else if (h < 240) { g = x; b = c; }
        else if (h < 300) { r = x; b = c; }
        else { r = c; b = x; }
        return Color.FromArgb(alpha,
            (byte)Math.Clamp(Math.Round((r + m) * 255), 0, 255),
            (byte)Math.Clamp(Math.Round((g + m) * 255), 0, 255),
            (byte)Math.Clamp(Math.Round((b + m) * 255), 0, 255));
    }
}
