using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Serialization;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics;

namespace OffWorkWidget.WinUI;

public sealed partial class MainWindow
{
    void UpdateAppearance()
    {
        long appearanceStarted = GlassProfile.Timestamp();
        double layoutMs = 0;
        if (analysisRegionsDirty)
        {
            long layoutStarted = GlassProfile.Timestamp();
            UpdateAnalysisRegions();
            layoutMs = GlassProfile.Ms(layoutStarted);
        }
        double textTarget;
        double glassTarget;
        bool captureMetricsTrusted = desktopSource.IsReady;
        bool holdLastToneDuringRecovery = !captureMetricsTrusted && desktopSource.LastError == null;
        if (settings.AutomaticAppearance)
        {
            if (captureMetricsTrusted)
            {
                double textLight = desktopSource.TextRegionLuminance ?? desktopSource.TextLuminance;
                textTarget = textLight < .51 ? 1 : textLight > .60 ? 0 : textAppearanceInitialized ? textTargetTone : textLight < .55 ? 1 : 0;
                double light = desktopSource.Luminance;
                glassTarget = light < .51 ? 1 : light > .60 ? 0 : glassAppearanceInitialized ? glassTargetTone : light < .55 ? 1 : 0;
            }
            else if (holdLastToneDuringRecovery && textAppearanceInitialized && glassAppearanceInitialized)
            {
                // Preserve the last measured scene tone while the GPU/DWM surface recovers so
                // Light-theme Windows over a Dark app never strobe bright white <-> dark black.
                textTarget = textTargetTone;
                glassTarget = glassTargetTone;
            }
            else
            {
                double sysDark = SystemTheme.IsDark() ? 1.0 : 0.0;
                textTarget = sysDark;
                glassTarget = sysDark;
            }
        }
        else
        {
            glassTarget = settings.NightMode ? 1.0 : 0.0;
            if (captureMetricsTrusted)
            {
                // Both manual materials stay fixed, but the outer heading
                // follows the background so it stays readable on any wallpaper.
                double textLight = desktopSource.TextRegionLuminance ?? desktopSource.TextLuminance;
                textTarget = textLight < .51 ? 1 : textLight > .60 ? 0 : textAppearanceInitialized ? textTargetTone : textLight < .55 ? 1 : 0;
            }
            else if (holdLastToneDuringRecovery && textAppearanceInitialized)
            {
                textTarget = textTargetTone;
            }
            else textTarget = SystemTheme.IsDark() ? 1.0 : 0.0;
        }

        bool liquidGlassHealthy = string.IsNullOrEmpty(LiquidGlassWinUI.LiquidGlassBrush.LastError);
        bool useLiquidGlass = liquidGlassHealthy && desktopSource.IsReady &&
            (!desktopSource.IsUsingOcclusionFallback || koi3DPausedGlass);
        bool pureTransparentFallback = !useLiquidGlass;
        if (pureTransparentFallback != lastPureTransparentFallback)
        {
            if (textAppearanceClock.IsRunning)
            {
                UpdateTextTransition();
                textFromTone = lightness;
                textAppearanceClock.Restart();
            }
            lastPureTransparentFallback = pureTransparentFallback;
        }

        if (!textAppearanceInitialized)
        {
            textAppearanceInitialized = true;
            lightness = textFromTone = textTargetTone = textTarget;
        }
        else if (textTarget != textTargetTone)
        {
            if (!desktopSource.IsReady)
            {
                lightness = textFromTone = textTargetTone = textTarget;
                textAppearanceClock.Reset();
            }
            else
            {
                UpdateTextTransition();
                textFromTone = lightness; textTargetTone = textTarget;
                textAppearanceClock.Restart();
            }
        }
        UpdateTextTransition();

        // The inner stats/wish card keeps the day/night material; only the text
        // ink follows the background.
        if (settings.AutomaticAppearance)
        {
            if (captureMetricsTrusted && desktopSource.StatsDark is bool dark) statsDark = dark;
            else if (!captureMetricsTrusted && !statsAppearanceInitialized) statsDark = textTarget > .5;
        }
        else statsDark = settings.NightMode;
        double targetTone = statsDark ? 1 : 0;
        if (!statsAppearanceInitialized)
        {
            statsAppearanceInitialized = true;
            statsTone = statsFromTone = statsTargetTone = targetTone;
        }
        else if (targetTone != statsTargetTone)
        {
            if (!desktopSource.IsReady)
            {
                statsTone = statsFromTone = statsTargetTone = targetTone;
                statsAppearanceClock.Reset();
            }
            else
            {
                UpdateStatsTransition();
                statsFromTone = statsTone; statsTargetTone = targetTone;
                statsAppearanceClock.Restart();
            }
        }
        UpdateStatsTransition();
        UpdateTransparentRimBrush();
        desktopSource.SetCaptureVisualHidden(pureTransparentFallback);

        bool showStatsCard = EffectiveShowStatsCard;
        Brush statsBrush = (!showStatsCard || pureTransparentFallback)
            ? transparentStatsBrush
            : (liquidGlassHealthy ? (Brush)statsGlass : statsBackground);
        if (stats.Background != statsBrush) stats.Background = statsBrush;
        if (stats.BorderThickness.Top != 0)
        {
            stats.BorderThickness = new Thickness(0);
            stats.BorderBrush = null;
        }

        var expBg = useLiquidGlass ? (Brush)glass.Brush : glassFallback;
        if (backdropCard.Background != expBg) backdropCard.Background = expBg;
        if (backdropCard.BorderThickness.Top != 0)
        {
            backdropCard.BorderThickness = new Thickness(0);
            backdropCard.BorderBrush = null;
        }
        if (!useLiquidGlass && backdropCard.CornerRadius.TopLeft != 0)
            backdropCard.CornerRadius = new CornerRadius(0);

        // Manual modes only dye the glass when the wallpaper fights the chosen
        // palette; automatic mode stays pure optical glass.
        double tintTarget = 0;
        // Manual night uses a charcoal tint; day stays clear frost.
        if (!settings.AutomaticAppearance && settings.NightMode) tintTarget = .5;
        // Manual day is a clear frost, manual night a smoked frost: both diffuse
        // the wallpaper instead of switching material with the background.
        double blurTarget = !settings.AutomaticAppearance ? 6 : 0;
        if (Math.Abs(glass.Brush.BlurAmount - blurTarget) > .01) glass.Brush.BlurAmount = blurTarget;
        if (!glassAppearanceInitialized)
        {
            glassAppearanceInitialized = true;
            glassTone = glassFromTone = glassTargetTone = glassTarget;
            glassTint = glassFromTint = glassTargetTint = tintTarget;
        }
        else if (glassTarget != glassTargetTone || tintTarget != glassTargetTint)
        {
            if (!desktopSource.IsReady)
            {
                glassTone = glassFromTone = glassTargetTone = glassTarget;
                glassTint = glassFromTint = glassTargetTint = tintTarget;
                glassAppearanceClock.Reset();
            }
            else
            {
                UpdateGlassTransition();
                glassFromTone = glassTone; glassTargetTone = glassTarget;
                glassFromTint = glassTint; glassTargetTint = tintTarget;
                glassAppearanceClock.Restart();
            }
        }
        UpdateGlassTransition();

        // Defer heavy XAML RequestedTheme tree rebuilds off active drag AND background window crossings
        // (prevents 6-12ms UI-thread frame hitches), always scheduling a trailing sync so the final
        // theme state is never dropped once motion settles.
        if (!isDragging)
        {
            var theme = glassTarget > .5 ? ElementTheme.Dark : ElementTheme.Light;
            if (surface.RequestedTheme != theme || hostSurface.RequestedTheme != theme)
            {
                long nowThemeMs = elapsed.ElapsedMilliseconds;
                bool motionActive = desktopSource.IsBackgroundMoving;
                long waitMs = motionActive
                    ? 280
                    : (settings.AutomaticAppearance ? 650 - (nowThemeMs - lastRequestedThemeSwitchAt) : 0);
                if (waitMs <= 0)
                {
                    themeSyncTimer?.Stop();
                    lastRequestedThemeSwitchAt = nowThemeMs;
                    DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, ApplyLatestRequestedTheme);
                }
                else
                {
                    if (themeSyncTimer == null)
                    {
                        themeSyncTimer = DispatcherQueue.CreateTimer();
                        themeSyncTimer.IsRepeating = false;
                        themeSyncTimer.Tick += (_, __) =>
                        {
                            if (disposed || isDragging) return;
                            if (desktopSource.IsBackgroundMoving)
                            {
                                themeSyncTimer.Interval = TimeSpan.FromMilliseconds(220);
                                themeSyncTimer.Start();
                                return;
                            }
                            lastRequestedThemeSwitchAt = elapsed.ElapsedMilliseconds;
                            ApplyLatestRequestedTheme();
                        };
                    }
                    if (!themeSyncTimer.IsRunning)
                    {
                        themeSyncTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(32, waitMs));
                        themeSyncTimer.Start();
                    }
                }
            }
        }
        if (desktopSource.NeedsAnimation?.Invoke() == true) desktopSource.WakeRendering();
        GlassProfile.Appearance(GlassProfile.Ms(appearanceStarted), layoutMs, 0, 0,
            textTarget, glassTarget, statsDark, settings.AutomaticAppearance);
    }

    DispatcherQueueTimer? themeSyncTimer;

    void ApplyLatestRequestedTheme()
    {
        if (disposed || isDragging) return;
        var latestTheme = glassTargetTone > .5 ? ElementTheme.Dark : ElementTheme.Light;
        if (surface.RequestedTheme != latestTheme)
        {
            surface.RequestedTheme = latestTheme;
            WindowBackdropCapture.PreferDarkOcclusion = latestTheme == ElementTheme.Dark;
            UiTypography.Apply(surface, latestTheme == ElementTheme.Dark);
            countdownStream?.SyncSlimMetrics(latestTheme == ElementTheme.Dark);
            fittedCaptionText = null;
            FitCaptionToColumn();
            FitCountdownToColumn();
        }
        if (hostSurface.RequestedTheme != latestTheme && surface.RequestedTheme == latestTheme)
            hostSurface.RequestedTheme = latestTheme;
    }

    double lastRenderedGlassTone = double.NaN, lastRenderedGlassTint = double.NaN;
    double lastRenderedTextTone = double.NaN;
    bool lastRenderedTextCelestial, lastRenderedTextRich3D, lastPureTransparentFallback, lastRenderedTextTransparent;
    double lastRenderedStatsTone = double.NaN, lastRenderedStatsLightness = double.NaN;
    bool lastRenderedStatsShowCard, lastRenderedStatsCelestial, lastRenderedStatsRich3D, lastRenderedStatsTransparent;
    byte lastRenderedEyeTone = 255;
    int cachedCelestialEffectId = -1;
    bool cachedCelestialEnabled;

    internal void InvalidateCelestialHeadingCache() => cachedCelestialEffectId = -1;

    bool UsesCelestialLightHeading()
    {
        if (lightness >= 0.5 || koi3DRenderer != null) return false;
        int activeEff = shopEffectPreview ?? ambientEffectKind;
        if (!EffectCatalog.UsesCelestialLightHeading(activeEff)) return false;
        if (activeEff == cachedCelestialEffectId) return cachedCelestialEnabled;
        bool ok = (shopEffectPreview.HasValue || privacy.EffectUnlocked(activeEff)) &&
                  privacy.GetEffectParameters(activeEff).Opacity >= 40;
        cachedCelestialEffectId = activeEff;
        cachedCelestialEnabled = ok;
        return ok;
    }

    void UpdateAnalysisRegions()
    {
        if (!analysisRegionsDirty || disposed || exiting) return;
        if (caption.ActualWidth <= 0 || countdown.ActualWidth <= 0) return;
        try
        {
            var a = caption.TransformToVisual(surface).TransformPoint(new Point(0, 0));
            var b = countdown.TransformToVisual(surface).TransformPoint(new Point(0, 0));
            double dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
            double left = Math.Min(a.X, b.X), top = Math.Min(a.Y, b.Y);
            double right = Math.Max(a.X + caption.ActualWidth, b.X + countdown.ActualWidth);
            double bottom = Math.Max(a.Y + caption.ActualHeight, b.Y + countdown.ActualHeight);
            int textX = (int)Math.Floor(left * dpi), textY = (int)Math.Floor(top * dpi);
            int textW = (int)Math.Ceiling((right - left) * dpi), textH = (int)Math.Ceiling((bottom - top) * dpi);
            int statsX = 0, statsY = 0, statsW = 0, statsH = 0;
            if (stats.ActualWidth > 0 && stats.ActualHeight > 0)
            {
                var origin = stats.TransformToVisual(surface).TransformPoint(new Point(0, 0));
                statsX = (int)Math.Round(origin.X * dpi); statsY = (int)Math.Round(origin.Y * dpi);
                statsW = (int)Math.Round(stats.ActualWidth * dpi); statsH = (int)Math.Round(stats.ActualHeight * dpi);
            }
            desktopSource.SetAnalysisRegions(textX, textY, textW, textH, statsX, statsY, statsW, statsH);
            analysisRegionsDirty = false;
        }
        catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex)) { }
    }

    void UpdateGlassTransition()
    {
        if (disposed || !glassAppearanceInitialized) return;
        bool running = glassAppearanceClock.IsRunning && uiSettings.AnimationsEnabled;
        if (running)
        {
            double progress = Math.Clamp(glassAppearanceClock.Elapsed.TotalMilliseconds / 320, 0, 1);
            double eased = progress * progress * (3 - 2 * progress);
            glassTone = glassFromTone + (glassTargetTone - glassFromTone) * eased;
            glassTint = glassFromTint + (glassTargetTint - glassFromTint) * eased;
            if (progress >= 1) glassAppearanceClock.Stop();
        }
        else
        {
            glassTone = glassTargetTone;
            glassTint = glassTargetTint;
            if (glassAppearanceClock.IsRunning) glassAppearanceClock.Stop();
        }
        if (glassTone != lastRenderedGlassTone || glassTint != lastRenderedGlassTint)
        {
            lastRenderedGlassTone = glassTone;
            lastRenderedGlassTint = glassTint;
            const double darkGlassTint = 24;
            double tintRGB = 255 + (darkGlassTint - 255) * glassTone;
            if (Math.Abs(glass.Brush.TintR - tintRGB) > .5) glass.Brush.TintR = glass.Brush.TintG = glass.Brush.TintB = tintRGB;
            if (Math.Abs(glass.Brush.TintA - glassTint) > .001) glass.Brush.TintA = glassTint;
            var fallback = Windows.UI.Color.FromArgb(0, 0, 0, 0);
            if (glassFallback.Color != fallback) glassFallback.Color = fallback;
            if (glass.Brush.FallbackColor != fallback) glass.Brush.FallbackColor = fallback;
        }
        if (glass.IsAnimating)
        {
            glass.UpdateInteraction(uiSettings.AnimationsEnabled);
            if (Math.Abs(statsGlass.GlareAngle - glass.Brush.GlareAngle) > .01) statsGlass.GlareAngle = glass.Brush.GlareAngle;
            double innerGlare = glass.Brush.GlareFactor * .5;
            if (Math.Abs(statsGlass.GlareFactor - innerGlare) > .005) statsGlass.GlareFactor = innerGlare;
        }
    }

    void UpdateTextTransition()
    {
        if (disposed || !textAppearanceInitialized) return;
        bool running = textAppearanceClock.IsRunning && uiSettings.AnimationsEnabled;
        if (running)
        {
            // Ignore a momentary reversal before fading the transparent ink to its new contrast.
            double holdMs = lastPureTransparentFallback ? 24 : 0;
            double durationMs = lastPureTransparentFallback ? 64 : isDragging ? 150 : 320;
            double progress = Math.Clamp((textAppearanceClock.Elapsed.TotalMilliseconds - holdMs) / durationMs, 0, 1);
            double eased = progress * progress * (3 - 2 * progress);
            lightness = textFromTone + (textTargetTone - textFromTone) * eased;
            if (progress >= 1) textAppearanceClock.Stop();
        }
        else
        {
            lightness = textTargetTone;
            if (textAppearanceClock.IsRunning) textAppearanceClock.Stop();
        }
        bool celestialWhite = UsesCelestialLightHeading();
        bool rich3DEffect = ambientEffectKind is Koi3DShopEffect or 13 or 25 or 26;
        bool transparentCard = lastPureTransparentFallback;
        if (lightness == lastRenderedTextTone && celestialWhite == lastRenderedTextCelestial &&
            rich3DEffect == lastRenderedTextRich3D && transparentCard == lastRenderedTextTransparent)
            return;
        lastRenderedTextTone = lightness;
        lastRenderedTextCelestial = celestialWhite;
        lastRenderedTextRich3D = rich3DEffect;
        lastRenderedTextTransparent = transparentCard;

        // Cap upper luminance at ~224 instead of pure 255 so white ink on dark/black backgrounds feels soft and comfortable rather than glaring
        byte channel = (byte)Math.Round(20 + 204 * lightness);
        var color = Windows.UI.Color.FromArgb(255, channel, channel, channel);
        if (foreground.Color != color) foreground.Color = color;
        var headingColor = celestialWhite ? Colors.White : color;
        if (headingForeground.Color != headingColor) headingForeground.Color = headingColor;
        if (GlassProfile.Enabled && transparentCard && !celestialWhite && lightness == textTargetTone)
            GlassProfile.Event(textTargetTone > .5 ? "transparent-ink-light" : "transparent-ink-dark");
        if (celestialWhite)
        {
            captionStream.SetSoftShadow(0.75f, 5.5f, 1.0f);
            countdownStream.SetSoftShadow(0.82f, 7.5f, 1.2f);
        }
        else if (rich3DEffect)
        {
            // Subtle glass-surface text separation so countdown stays razor-sharp when bright 3D koi swim behind digits
            float lift = lightness >= 0.45 ? 1.0f : 0.48f;
            captionStream.SetSoftShadow(0.32f * lift, 4.5f, 0.8f);
            countdownStream.SetSoftShadow(0.46f * lift, 6.0f, 1.0f);
        }
        else if (transparentCard && lightness >= 0.5)
        {
            // Very gentle shadow for soft off-white ink on dark transparent background without glare or halo
            captionStream.SetSoftShadow(0.18f, 3.0f, 0.6f);
            countdownStream.SetSoftShadow(0.24f, 4.0f, 0.7f);
        }
        else
        {
            captionStream.SetSoftShadow(0f);
            countdownStream.SetSoftShadow(0f);
        }
        var ringColor = Windows.UI.Color.FromArgb(255, (byte)Math.Round(154 + 46 * lightness), (byte)Math.Round(126 + 55 * lightness), (byte)Math.Round(67 + 67 * lightness));
        if (coinScoreRingAccent.Color != ringColor) coinScoreRingAccent.Color = ringColor;
        if (transparentCard) UpdateTransparentRimBrush();
    }

    void InitTransparentRimOverlay()
    {
        transparentRimOuterBrush.GradientStops.Add(new GradientStop { Offset = 0.0, Color = Windows.UI.Color.FromArgb(14, 255, 255, 255) });
        transparentRimOuterBrush.GradientStops.Add(new GradientStop { Offset = 0.5, Color = Windows.UI.Color.FromArgb(3, 255, 255, 255) });
        transparentRimOuterBrush.GradientStops.Add(new GradientStop { Offset = 1.0, Color = Windows.UI.Color.FromArgb(8, 255, 255, 255) });

        transparentRimBrush.GradientStops.Add(new GradientStop { Offset = 0.0, Color = Windows.UI.Color.FromArgb(18, 255, 255, 255) });
        transparentRimBrush.GradientStops.Add(new GradientStop { Offset = 0.45, Color = Windows.UI.Color.FromArgb(4, 255, 255, 255) });
        transparentRimBrush.GradientStops.Add(new GradientStop { Offset = 0.78, Color = Windows.UI.Color.FromArgb(3, 255, 255, 255) });
        transparentRimBrush.GradientStops.Add(new GradientStop { Offset = 1.0, Color = Windows.UI.Color.FromArgb(10, 255, 255, 255) });

        transparentRimOuterHalo.BorderBrush = transparentRimOuterBrush;
        transparentRimInnerBevel.BorderBrush = transparentRimBrush;
        transparentRimOverlay.Children.Add(transparentRimOuterHalo);
        transparentRimOverlay.Children.Add(transparentRimInnerBevel);
    }

    void UpdateTransparentRimBrush()
    {
        // Smoothly feather in only on dark backgrounds (lightness 0.5 -> 1.0); completely hidden on light backgrounds
        double targetOpacity = lastPureTransparentFallback ? Math.Clamp((lightness - 0.5) * 2.0, 0.0, 1.0) : 0.0;
        double currentOpacity = transparentRimOverlay.Opacity;
        if (Math.Abs(targetOpacity - currentOpacity) < 0.002)
        {
            var settledVis = targetOpacity > 0.005 ? Visibility.Visible : Visibility.Collapsed;
            if (transparentRimOverlay.Visibility != settledVis)
                transparentRimOverlay.Visibility = settledVis;
            return;
        }
        double nextOpacity = Math.Abs(targetOpacity - currentOpacity) < 0.02
            ? targetOpacity
            : currentOpacity + (targetOpacity - currentOpacity) * 0.35;
        if (Math.Abs(transparentRimOverlay.Opacity - nextOpacity) > 0.001)
            transparentRimOverlay.Opacity = nextOpacity;
        var rimVis = nextOpacity > 0.005 ? Visibility.Visible : Visibility.Collapsed;
        if (transparentRimOverlay.Visibility != rimVis)
            transparentRimOverlay.Visibility = rimVis;
    }

    void UpdateStatsTransition()
    {
        if (disposed || !statsAppearanceInitialized) return;
        bool running = statsAppearanceClock.IsRunning && uiSettings.AnimationsEnabled;
        if (running)
        {
            double progress = Math.Clamp(statsAppearanceClock.Elapsed.TotalMilliseconds / 320, 0, 1);
            double eased = progress * progress * (3 - 2 * progress);
            statsTone = statsFromTone + (statsTargetTone - statsFromTone) * eased;
            if (progress >= 1) statsAppearanceClock.Stop();
        }
        else
        {
            statsTone = statsTargetTone;
            if (statsAppearanceClock.IsRunning) statsAppearanceClock.Stop();
        }
        bool showStatsCard = EffectiveShowStatsCard;
        bool celestialWhite = UsesCelestialLightHeading();
        bool rich3DStats = ambientEffectKind is Koi3DShopEffect or 13 or 25 or 26 || (lastPureTransparentFallback && lightness >= 0.5);
        if (statsTone == lastRenderedStatsTone &&
            lightness == lastRenderedStatsLightness &&
            showStatsCard == lastRenderedStatsShowCard &&
            celestialWhite == lastRenderedStatsCelestial &&
            rich3DStats == lastRenderedStatsRich3D && lastPureTransparentFallback == lastRenderedStatsTransparent &&
            eyeGlass.GradientStops.Count > 0)
            return;
        lastRenderedStatsTone = statsTone;
        lastRenderedStatsLightness = lightness;
        lastRenderedStatsShowCard = showStatsCard;
        lastRenderedStatsCelestial = celestialWhite;
        lastRenderedStatsRich3D = rich3DStats;
        lastRenderedStatsTransparent = lastPureTransparentFallback;

        byte Mix(double light, double dark) => (byte)Math.Round(light + (dark - light) * statsTone);
        // Match top celestial white-text + soft-shadow style in light mode so top & bottom stay 100% unified.
        double statsInkLevel = celestialWhite ? 1.0 : (showStatsCard && !lastPureTransparentFallback && statsTone > 0.5 ? Math.Max(lightness, statsTone) : lightness);
        byte inkTone = (byte)Math.Round(20 + 235 * statsInkLevel);
        var ink = Windows.UI.Color.FromArgb(255, inkTone, inkTone, inkTone);
        if (statsForeground.Color != ink) statsForeground.Color = ink;
        float stats3DAlpha = rich3DStats ? (lastPureTransparentFallback ? 0.24f : (lightness >= 0.45 ? 0.40f : 0.18f)) : 0f;
        foreach (var (host, isValue) in statShadowHosts)
            host.SetSoftShadow(celestialWhite ? (isValue ? 0.80f : 0.72f) : (isValue ? stats3DAlpha : stats3DAlpha * 0.82f), isValue ? 6.5f : 5.0f, 1.0f);
        // The eye sits on the stats card, so derive its chip tone from the card
        // (light card -> dark chip, black card -> light chip), not the outer ink.
        byte eyeTone = (byte)Math.Round(20 + 235 * (showStatsCard ? statsTone : (celestialWhite ? 1.0 : lightness)));
        bool createdStops = false;
        if (eyeGlass.GradientStops.Count == 0)
        {
            createdStops = true;
            foreach (var brush in new[] { eyeGlass, eyeHoverGlass, eyePressedGlass })
            {
                brush.Center = new Windows.Foundation.Point(.5, .5);
                brush.GradientOrigin = new Windows.Foundation.Point(.5, .5);
                brush.RadiusX = .5;
                brush.RadiusY = .5;
                foreach (double offset in new[] { 0d, .45, .7, .88, 1d })
                    brush.GradientStops.Add(new GradientStop { Offset = offset });
            }
        }
        if (createdStops || eyeTone != lastRenderedEyeTone)
        {
            lastRenderedEyeTone = eyeTone;
            // Long feathered fade with no rim, matching the settings arrows.
            void SetEyeChip(RadialGradientBrush brush, byte a0, byte a1, byte a2, byte a3)
            {
                brush.GradientStops[0].Color = Windows.UI.Color.FromArgb(a0, eyeTone, eyeTone, eyeTone);
                brush.GradientStops[1].Color = Windows.UI.Color.FromArgb(a1, eyeTone, eyeTone, eyeTone);
                brush.GradientStops[2].Color = Windows.UI.Color.FromArgb(a2, eyeTone, eyeTone, eyeTone);
                brush.GradientStops[3].Color = Windows.UI.Color.FromArgb(a3, eyeTone, eyeTone, eyeTone);
                brush.GradientStops[4].Color = Windows.UI.Color.FromArgb(0, eyeTone, eyeTone, eyeTone);
            }
            SetEyeChip(eyeGlass, 20, 18, 13, 6);
            SetEyeChip(eyeHoverGlass, 34, 30, 21, 10);
            SetEyeChip(eyePressedGlass, 46, 41, 29, 14);
        }
        double tintStrength = 1 - .75 * (1 - statsTone) * lightness;
        var tint = celestialWhite
            ? Windows.UI.Color.FromArgb(148, 28, 34, 48)
            : Windows.UI.Color.FromArgb((byte)Math.Round(210 * tintStrength), Mix(245, 34), Mix(245, 36), Mix(248, 42));
        if (statsBackground.Color != tint) statsBackground.Color = tint;
        if (statsGlass.FallbackColor != tint) statsGlass.FallbackColor = tint;
        if (Math.Abs(statsGlass.TintR - tint.R) > .5) { statsGlass.TintR = tint.R; statsGlass.TintG = tint.G; statsGlass.TintB = tint.B; }
        double alpha = celestialWhite ? 0.16 : (.42 - .06 * statsTone) * tintStrength;
        if (Math.Abs(statsGlass.TintA - alpha) > .001) statsGlass.TintA = alpha;
    }

    void PopEyeButton()
    {
        if (disposed || !uiSettings.AnimationsEnabled) return;
        var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(earningsEye);
        visual.CenterPoint = new System.Numerics.Vector3((float)earningsEye.ActualWidth / 2, (float)earningsEye.ActualHeight / 2, 0);
        var spring = visual.Compositor.CreateSpringVector3Animation();
        spring.DampingRatio = .32f;
        spring.Period = TimeSpan.FromMilliseconds(220);
        spring.InitialValue = new System.Numerics.Vector3(1.18f, 1.18f, 1);
        spring.FinalValue = new System.Numerics.Vector3(1, 1, 1);
        visual.StartAnimation("Scale", spring);
    }

    async Task<bool> RevealSalary(XamlRoot root)
    {
        var promptTheme = SalaryPrivacyController.ResolvePromptDarkMode(settings, SystemTheme.IsDark())
            ? ElementTheme.Dark
            : ElementTheme.Light;
        bool unlocked = await PrivacyPrompts.UnlockAsync(root, privacy, promptTheme);
        if (exiting || disposed) return false;
        decimal storedSalary = privacy.LoadSalary();
        if (settings.Salary != storedSalary) { settings.Salary = storedSalary; HideSalary(); }
        if (!unlocked) return false;
        settings.Salary = privacy.LoadSalary();
        salaryPrivacy.MarkRevealed(settings, DateTime.Now);
        Refresh();
        return true;
    }

}
