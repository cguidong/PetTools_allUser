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
    double lastRestStatFont = double.NaN;
    bool lastRestUnset, lastRestDark;

    void UpdateRestTypography()
    {
        bool unset = rest.Text == "未设置";
        bool compact = unset || rest.Text == "休息日" || rest.Text == "未开始" || rest.Text.Contains('h') || rest.Text.Contains('/') || (UseCompactPetlessCard && settings.ShowSalaryLayout && !EffectiveStealthMode);
        double logicalSize = compact ? 18 : 20;
        double dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96d;
        double statFont = Math.Round(logicalSize * PhysicalScale * dpi) / dpi;
        bool dark = surface.RequestedTheme == ElementTheme.Dark;
        if (statFont == lastRestStatFont && unset == lastRestUnset && dark == lastRestDark &&
            rest.FontSize == statFont && pay.FontSize == statFont && earned.FontSize == statFont)
            return;
        lastRestStatFont = statFont;
        lastRestUnset = unset;
        lastRestDark = dark;
        if (rest.FontSize != statFont) rest.FontSize = statFont;
        if (pay.FontSize != statFont) pay.FontSize = statFont;
        if (earned.FontSize != statFont) earned.FontSize = statFont;
        UiTypography.SetWeight(rest, unset ? Microsoft.UI.Text.FontWeights.Normal : Microsoft.UI.Text.FontWeights.SemiBold, dark);
        UiTypography.SetWeight(pay, Microsoft.UI.Text.FontWeights.SemiBold, dark);
        UiTypography.SetWeight(earned, Microsoft.UI.Text.FontWeights.SemiBold, dark);
    }

    void ApplyTypography()
    {
        double scale = PhysicalScale, dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
        double Size(double logical) => Math.Round(logical * scale * dpi) / dpi;
        card.UseLayoutRounding = true;
        coinScoreBadge.UseLayoutRounding = true;
        coinScore.FontSize = Size(18);
        coinScoreHeading.FontSize = Size(12);
        coinScoreTarget.FontSize = Size(14); coinScoreDivider.FontSize = Size(13);
        coinScoreNumbers.Spacing = Size(4);
        coinScoreWords.Spacing = Size(1); coinScoreContent.Spacing = Size(8);
        coinScoreRingHost.Width = coinScoreRingHost.Height = Size(26);
        coinScoreBadge.Padding = new Thickness(0); coinScoreBadge.BorderThickness = new Thickness(0);
        coinScoreBadge.Margin = new Thickness(0, Size(6), Size(16), 0);
        coinBankButton.Width = Size(32); coinBankButton.Height = Size(36);
        coinBankButton.Margin = new Thickness(0, 0, Size(4), Size(10));
        ApplyCoinJarPosition();
        coinBankBalance.Padding = new Thickness(Size(9), Size(5), Size(9), Size(5));
        coinBankBalanceText.FontSize = Size(13);
        var statAlign = HorizontalAlignment.Center;
        var typoMetrics = WidgetTypographyMetrics.Compute(EffectiveScale, scale, dpi);
        caption.FontSize = Size(15); caption.CharacterSpacing = 0;
        countdown.FontSize = Size(31); countdown.CharacterSpacing = -15; Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(countdown, FontNumeralAlignment.Tabular); countdown.Margin = new Thickness(0, typoMetrics.CountdownTopMargin, 0, typoMetrics.CountdownBottomMargin); ApplyCountdownWeight(animate: false);
        if (salaryHeader != null)
        {
            salaryHeader.HorizontalAlignment = statAlign;
            salaryHeader.Height = Size(20);
        }
        foreach (var heading in statTitles)
        {
            heading.FontSize = Size(13.5);
            heading.Opacity = 1.0;
            heading.HorizontalAlignment = statAlign;
            heading.VerticalAlignment = VerticalAlignment.Center;
            if (heading.Parent is ShadowTextHost shadowParent)
            {
                shadowParent.HorizontalAlignment = statAlign;
                if (shadowParent.Parent is StackPanel hp && hp != salaryHeader)
                    heading.Height = Size(20);
            }
            else if (heading.Parent is StackPanel parent && parent != salaryHeader)
                heading.Height = Size(20);
            UiTypography.SetWeight(heading, Microsoft.UI.Text.FontWeights.Normal, surface.RequestedTheme == ElementTheme.Dark);
            heading.IsTextScaleFactorEnabled = false;
        }
        foreach (var value in new[] { rest, pay, earned })
        {
            value.FontSize = Size(20); value.IsTextScaleFactorEnabled = false;
            value.LineHeight = 0; value.LineStackingStrategy = LineStackingStrategy.MaxHeight;
            value.TextLineBounds = TextLineBounds.Tight;
            value.VerticalAlignment = VerticalAlignment.Center;
            value.HorizontalAlignment = statAlign;
            UiTypography.SetWeight(value, Microsoft.UI.Text.FontWeights.SemiBold, surface.RequestedTheme == ElementTheme.Dark);
            if (value.Parent is ShadowTextHost valueHost && valueHost.Parent is Border wrappedSlot)
            {
                valueHost.HorizontalAlignment = statAlign;
                wrappedSlot.Height = Size(28);
                wrappedSlot.HorizontalAlignment = statAlign;
            }
            else if (value.Parent is Border valueSlot)
            {
                valueSlot.Height = Size(28);
                valueSlot.HorizontalAlignment = statAlign;
            }
        }
        foreach (var value in wishPagePercents)
        {
            value.FontSize = Size(17); value.IsTextScaleFactorEnabled = false;
            value.LineHeight = 0; value.LineStackingStrategy = LineStackingStrategy.MaxHeight;
            value.TextLineBounds = TextLineBounds.Tight;
            value.VerticalAlignment = VerticalAlignment.Center;
            UiTypography.SetWeight(value, Microsoft.UI.Text.FontWeights.SemiBold, surface.RequestedTheme == ElementTheme.Dark);
            if (value.Parent is Border valueSlot) valueSlot.Height = Size(28);
        }
        foreach (var name in wishPageNames)
        {
            name.FontSize = Size(14.5);
            name.Opacity = 1.0;
            name.HorizontalAlignment = HorizontalAlignment.Left;
            if (name.Parent is ShadowTextHost wh) wh.HorizontalAlignment = HorizontalAlignment.Stretch;
            UiTypography.SetWeight(name, Microsoft.UI.Text.FontWeights.Medium, surface.RequestedTheme == ElementTheme.Dark);
        }
        foreach (var bar in wishBarHosts) { bar.Height = Size(5); bar.Margin = new Thickness(0); }
        foreach (var track in wishBarTracks) track.CornerRadius = new CornerRadius(Size(2.5));
        foreach (var fill in wishBarFills) fill.CornerRadius = new CornerRadius(Size(2.5));
        UpdateRestTypography();
        caption.IsTextScaleFactorEnabled = false; countdown.IsTextScaleFactorEnabled = false;
        if (card.Child is Grid body)
        {
            double bodyVMargin = typoMetrics.BodyVerticalMargin;
            body.Margin = PetHidden
                ? new Thickness(Size(20), bodyVMargin, Size(20), bodyVMargin)
                : new Thickness(Size(20), bodyVMargin, Size(6), bodyVMargin);
            body.ColumnDefinitions[1].Width = new GridLength(PetHidden ? 0 : 132 * scale);
            body.ColumnSpacing = 0;
        }
        caption.HorizontalAlignment = HorizontalAlignment.Center;
        countdown.HorizontalAlignment = HorizontalAlignment.Center;
        FitCaptionToColumn();
        FitCountdownToColumn();
        pet.Visibility = PetHidden ? Visibility.Collapsed : Visibility.Visible;
        pet.Width = PetHidden ? 0 : 132 * scale; pet.Height = PetHidden ? 0 : 150 * scale;
        statsGlass.BlurAmount = Math.Max(3, 8 * scale);
        statsGlass.RefThickness = scale;
        statsGlass.RefFactor = Math.Sqrt(1 + (1.003 * 1.003 - 1) * scale * scale);
        statsGlass.GlareRange = 30 * Math.Sqrt(scale);
        statsGlass.RefFresnelRange = 30 * Math.Sqrt(scale);
        statsGlass.GlareHardness = statsGlass.RefFresnelHardness = 0;
        double statsVPadding = typoMetrics.StatsVerticalPadding;
        stats.Padding = (settings.ShowSalaryLayout && !EffectiveStealthMode) ? new Thickness(Size(6), statsVPadding, Size(6), statsVPadding) : new Thickness(Size(10), statsVPadding, Size(10), statsVPadding);
        stats.Margin = new Thickness(0); stats.CornerRadius = new CornerRadius(20 * scale);
        SynchronizeStatsGeometry();
        foreach (var page in wishPagePanels) { page.Spacing = Size(4); page.Margin = new Thickness(Size(12), 0, Size(12), 0); }
        foreach (var page in statsCorePages) if (page is StackPanel panel) { panel.Spacing = Size(4); panel.HorizontalAlignment = statAlign; }
        ApplyDotTypography();
        earningsEye.Width = Size(16); earningsEye.Height = Size(16);
        earningsVisibilityIcon.FontSize = Size(13); earningsVisibilityIcon.Opacity = 1.0;
    }

    string? fittedCaptionText;
    double fittedCaptionPreferred, fittedCaptionAvailable, fittedCaptionFont;

    void FitCaptionToColumn()
    {
        if (card.Child is not Grid body || string.IsNullOrEmpty(caption.Text)) return;
        double dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
        double preferred = Math.Round(15 * PhysicalScale * dpi) / dpi;
        double available = card.Width - body.Margin.Left - body.Margin.Right - body.ColumnDefinitions[1].Width.Value - body.ColumnSpacing - 2 / dpi;
        if (coinScoreBadge.Visibility == Visibility.Visible && coinScoreBadge.ActualWidth > 0)
            available = Math.Min(available, card.Width - body.Margin.Left - coinScoreBadge.Margin.Right - coinScoreBadge.ActualWidth - 8 * PhysicalScale);
        if (available <= 0) return;
        if (fittedCaptionText == caption.Text && fittedCaptionPreferred == preferred && fittedCaptionAvailable == available && caption.FontSize == fittedCaptionFont) return;
        fittedCaptionText = caption.Text; fittedCaptionPreferred = preferred; fittedCaptionAvailable = available;
        caption.FontSize = preferred;
        caption.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        if (caption.DesiredSize.Width > available)
            caption.FontSize = Math.Max(1, Math.Floor(preferred * available / caption.DesiredSize.Width * dpi) / dpi);
        fittedCaptionFont = caption.FontSize;
    }

    string? fittedCountdownText;
    double fittedCountdownPreferred, fittedCountdownAvailable, fittedCountdownFont;

    void FitCountdownToColumn()
    {
        if (card.Child is not Grid body || string.IsNullOrEmpty(countdown.Text)) return;
        double dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
        double preferred = Math.Round(31 * PhysicalScale * dpi) / dpi;
        double available = card.Width - body.Margin.Left - body.Margin.Right - body.ColumnDefinitions[1].Width.Value - body.ColumnSpacing - 4 / dpi;
        if (available <= 0) return;
        if (fittedCountdownText == countdown.Text && fittedCountdownPreferred == preferred && fittedCountdownAvailable == available && countdown.FontSize == fittedCountdownFont) return;
        fittedCountdownText = countdown.Text; fittedCountdownPreferred = preferred; fittedCountdownAvailable = available;
        countdown.FontSize = preferred;
        countdown.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        if (countdown.DesiredSize.Width > available)
            countdown.FontSize = Math.Max(6, Math.Floor(preferred * available / countdown.DesiredSize.Width * dpi) / dpi);
        fittedCountdownFont = countdown.FontSize;
        countdownStream?.SyncSlimMetrics(surface.RequestedTheme == ElementTheme.Dark);
    }

    string? lastSalaryLayoutRestText, lastSalaryLayoutPayText, lastSalaryLayoutEarnedText;
    double lastSalaryLayoutScale = double.NaN, lastSalaryLayoutDpi = double.NaN, lastSalaryLayoutEffScale = double.NaN;
    bool lastSalaryLayoutShow, lastSalaryLayoutStealth, lastSalaryLayoutPetHidden, lastSalaryLayoutCompact;
    int lastSalaryLayoutWinW, lastSalaryLayoutWinH;

    void UpdateSalaryLayout()
    {
        if (isDragging || disposed || petTransitionActive || stealthTransitionActive) return;
        double dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
        double layoutScale = PhysicalScale;
        bool showSalary = settings.ShowSalaryLayout && !EffectiveStealthMode;
        bool petHidden = PetHidden;
        bool compactPetless = UseCompactPetlessCard;
        double effScale = EffectiveScale;
        string restTxt = rest.Text ?? "", payTxt = pay.Text ?? "", earnedTxt = earned.Text ?? "";
        var curWinSize = native.Size;
        if (!layoutTransitionActive && !scalePreviewHostActive &&
            lastSalaryLayoutShow == showSalary &&
            lastSalaryLayoutStealth == EffectiveStealthMode &&
            lastSalaryLayoutPetHidden == petHidden &&
            lastSalaryLayoutCompact == compactPetless &&
            lastSalaryLayoutScale == layoutScale &&
            lastSalaryLayoutEffScale == effScale &&
            lastSalaryLayoutDpi == dpi &&
            lastSalaryLayoutWinW == curWinSize.Width &&
            lastSalaryLayoutWinH == curWinSize.Height &&
            (!showSalary || (lastSalaryLayoutRestText == restTxt && lastSalaryLayoutPayText == payTxt && lastSalaryLayoutEarnedText == earnedTxt)))
            return;

        if (card.Child is Grid body)
        {
            double bodyVMargin = WidgetTypographyMetrics.Compute(effScale, layoutScale, dpi).BodyVerticalMargin;
            double sidePadL = Math.Round(20 * layoutScale * dpi) / dpi;
            double sidePadR = Math.Round((petHidden ? 20 : 6) * layoutScale * dpi) / dpi;
            var margin = new Thickness(sidePadL, bodyVMargin, sidePadR, bodyVMargin);
            if (!body.Margin.Equals(margin)) body.Margin = margin;
            if (body.ColumnSpacing != 0) body.ColumnSpacing = 0;
        }
        if (showSalary)
        {
            // Measure the complete row, not the space left by the current window.
            // Extra-long amounts can expand the card without clipping the last glyph,
            // while resetting to the compact 368px baseline when amounts shrink.
            double widest = 0;
            foreach (FrameworkElement page in statsCorePages)
            {
                page.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
                widest = Math.Max(widest, page.DesiredSize.Width);
            }
            double needed = Math.Ceiling((widest + 2 / dpi) * 3 / layoutScale + 144);
            shownWidgetWidth = Math.Clamp(Math.Max(368, needed), 368, 396);
        }
        else
        {
            shownWidgetWidth = 368;
        }
        double scale = dpi * layoutScale;
        var size = new SizeInt32((int)Math.Ceiling(WidgetLogicalWidth * scale), (int)Math.Ceiling(WidgetLogicalHeight * scale));
        if (layoutTransitionActive)
        {
            layoutTargetWidth = size.Width; layoutTargetHeight = size.Height;
            return;
        }
        if (scalePreviewHostActive)
        {
            UpdateScalePreviewViewport(size.Width, size.Height);
            return;
        }
        if (native.Size.Width != size.Width || native.Size.Height != size.Height)
        {
            int insetW = 0, insetH = 0;
            if (desktopSource.TryGetHostRenderBounds(out _, out _, out int previousW, out int previousH))
            {
                insetW = Math.Max(0, native.Size.Width - previousW); insetH = Math.Max(0, native.Size.Height - previousH);
            }
            SetRenderGeometry(Math.Max(1, size.Width - insetW), Math.Max(1, size.Height - insetH), dpi, layoutScale);
            native.Resize(size);
            ClearTransparentHostBackground(); UpdateRenderViewport();
        }
        lastSalaryLayoutShow = showSalary;
        lastSalaryLayoutStealth = EffectiveStealthMode;
        lastSalaryLayoutPetHidden = petHidden;
        lastSalaryLayoutCompact = compactPetless;
        lastSalaryLayoutScale = layoutScale;
        lastSalaryLayoutEffScale = effScale;
        lastSalaryLayoutDpi = dpi;
        lastSalaryLayoutRestText = restTxt;
        lastSalaryLayoutPayText = payTxt;
        lastSalaryLayoutEarnedText = earnedTxt;
        var updatedSize = native.Size;
        lastSalaryLayoutWinW = updatedSize.Width;
        lastSalaryLayoutWinH = updatedSize.Height;
    }

    void UpdateRenderViewport()
    {
        if (disposed || layoutHostActive) return;
        if (scalePreviewHostActive)
        {
            UpdateScalePreviewViewport(scalePreviewWidth, scalePreviewHeight);
            return;
        }
        double scale = PhysicalScale;
        double dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
        pixelScale = dpi * scale;
        if (desktopSource.TryGetRenderBounds(out _, out _, out int renderW, out int renderH))
        {
            // Keep the captured bitmap at one physical pixel per displayed pixel.
            // Only the foreground card is transformed for the user's chosen scale.
            SetRenderGeometry(renderW, renderH, dpi, scale);
        }
        ApplyTypography();
        UpdateSurfaceClip();
    }

    void SetRenderGeometry(int renderWidth, int renderHeight, double dpi, double scale)
    {
        surface.Width = renderWidth / dpi; surface.Height = renderHeight / dpi;
        card.Width = surface.Width; card.Height = surface.Height;
        UpdateCompositionClip();
        desktopSource.SynchronizeGeometry();
        if (!petTransitionActive) surface.UpdateLayout();
    }

    void UpdateCompositionClip()
    {
        if (surface.Width <= 0 || surface.Height <= 0) return;
        var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(surface);
        visual.BorderMode = Microsoft.UI.Composition.CompositionBorderMode.Soft;
        if (surfaceGeometry == null)
        {
            surfaceGeometry = visual.Compositor.CreateRoundedRectangleGeometry();
            visual.Clip = visual.Compositor.CreateGeometricClip(surfaceGeometry);
        }
        // Inset the soft-AA composition clip by 1 DIP and remove the duplicate CornerRadius on
        // backdropCard so LiquidGlassBrush's 1px dark outer SDF fringe is trimmed cleanly and
        // GPU CompositionBorderMode.Soft owns the rounded edge with zero double-clip jaggedness.
        const float aaInset = 1.0f;
        float clipW = Math.Max(1f, (float)surface.Width - aaInset * 2f);
        float clipH = Math.Max(1f, (float)surface.Height - aaInset * 2f);
        float outerRadius = (float)Math.Min(36 * PhysicalScale, Math.Min(surface.Width, surface.Height) * .5);
        float clipRadius = Math.Max(1f, outerRadius - aaInset);
        surfaceGeometry.Offset = new System.Numerics.Vector2(aaInset, aaInset);
        surfaceGeometry.Size = new System.Numerics.Vector2(clipW, clipH);
        surfaceGeometry.CornerRadius = new System.Numerics.Vector2(clipRadius);
        if (backdropCard.CornerRadius.TopLeft != 0)
            backdropCard.CornerRadius = new CornerRadius(0);
        if (transparentRimOuterHalo.CornerRadius.TopLeft != clipRadius)
        {
            transparentRimOuterHalo.CornerRadius = new CornerRadius(clipRadius);
            transparentRimInnerBevel.CornerRadius = new CornerRadius(Math.Max(1f, clipRadius - 1f));
        }
        glass.SynchronizeScale(PhysicalScale);
        glass.Brush.ShapeRadius = Math.Clamp(outerRadius / Math.Max(1, Math.Min(surface.Width, surface.Height) * .5), 0, 1);
    }

    void SynchronizeStatsGeometry()
    {
        statsGlass.ShapeRadius = Math.Clamp(stats.CornerRadius.TopLeft / Math.Max(1, Math.Min(stats.ActualWidth, stats.ActualHeight) * .5 - 1), 0, 1);
    }

    void UpdateSurfaceClip()
    {
        if (scalePreviewHostActive && scalePreviewRevealPending) return;
        try
        {
            // Native hit testing follows the same child viewport as the composed clip.
            // The child has a real inset; the spare HWND row is not part of the card.
            int diameter = (int)Math.Round(72 * pixelScale);
            int left = scalePreviewHostActive ? scalePreviewInsetX : 0;
            int top = scalePreviewHostActive ? scalePreviewInsetY : 0;
            int width = Math.Max(1, scalePreviewWidth - scalePreviewInsetWidth);
            int height = Math.Max(1, scalePreviewHeight - scalePreviewInsetHeight);
            if (!scalePreviewHostActive)
            {
                width = native.Size.Width; height = native.Size.Height;
                if (desktopSource.TryGetHostRenderBounds(out int childX, out int childY, out int childWidth, out int childHeight))
                {
                    left = childX - native.Position.X; top = childY - native.Position.Y;
                    width = Math.Min(childWidth, (int)Math.Ceiling(surface.Width * Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0));
                    height = Math.Min(childHeight, (int)Math.Ceiling(surface.Height * Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0));
                }
            }
            // Keep the preview host region stable; composition owns the changing outline.
            // Shrinking its native corner before XAML presents can expose a white wedge.
            if (scalePreviewHostActive)
            {
                width = Math.Max(1, native.Size.Width - scalePreviewInsetWidth);
                height = Math.Max(1, native.Size.Height - scalePreviewInsetHeight);
                diameter = 0;
            }
            int right = left + Math.Max(1, width), bottom = top + Math.Max(1, height);
            var clipBounds = (left, top, right, bottom, diameter);
            if (surfaceClipBounds == clipBounds) return;
            // HRGN edges are binary. A real outward guard preserves the compositor's
            // partial-coverage pixels, including the right/bottom raster boundary.
            const int guard = 4;
            SetProp(hwnd, "OffWorkWidget.GlassDiameterPx", new IntPtr(diameter));
            SetProp(hwnd, "OffWorkWidget.GlassGuardPx", new IntPtr(guard));
            IntPtr region = CreateContentRegion(left, top, right, bottom, diameter, guard);
            if (region != IntPtr.Zero)
            {
                if (SetWindowRgn(hwnd, region, true) == 0)
                    DeleteObject(region); // Windows owns the region only after success.
                else
                {
                    // Retry identical geometry if its native backing couldn't be
                    // cleared during a transient resize; don't cache that failure.
                    surfaceClipBounds = ClearTransparentHostBackground() ? clipBounds : null;
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex.Message);
        }
    }

}
