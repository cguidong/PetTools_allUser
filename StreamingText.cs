using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace OffWorkWidget.WinUI;

internal sealed class StreamingText : Grid
{
    readonly TextBlock text;
    TextBlock? slimText;
    Storyboard? slimStory;
    bool slimActive;
    bool slimDark;
    readonly Border shadowHost = new() { IsHitTestVisible = false };
    readonly Canvas overlay = new() { IsHitTestVisible = false };
    readonly Windows.UI.ViewManagement.UISettings animationSettings = new();
    RichTextBlock? active;
    SpriteVisual? shadowVisual;
    DropShadow? softShadow;
    float targetShadowOpacity, targetShadowBlur = 9f, targetShadowOffsetY = 1.5f;
    double lastShadowW = -1, lastShadowH = -1;
    string? lastShadowText;
    float lastAppliedShadowOpacity = -1f, lastAppliedShadowBlur = -1f, lastAppliedShadowOffsetY = -1f;

    internal StreamingText(TextBlock text)
    {
        this.text = text;
        Children.Add(shadowHost);
        Children.Add(text);
        Children.Add(overlay);
        Unloaded += (_, __) => { StopSlimStory(); Stop(); };
        SizeChanged += (_, __) => { if (active != null) active.Width = Math.Max(0, TextWidth); SyncSoftShadow(); };
        text.SizeChanged += (_, __) => SyncSoftShadow(forceMask: true);
        text.Loaded += (_, __) => SyncSoftShadow(forceMask: true);
        text.ActualThemeChanged += (_, __) => SyncSoftShadow(forceMask: true);
    }

    internal void SetSoftShadow(float opacity, float blurRadius = 9f, float offsetY = 1.5f)
    {
        targetShadowOpacity = Math.Clamp(opacity, 0f, 1f);
        targetShadowBlur = blurRadius;
        targetShadowOffsetY = offsetY;
        SyncSoftShadow();
    }

    void SyncSoftShadow(bool forceMask = false)
    {
        float effectiveOpacity = (active != null || slimActive) ? 0f : targetShadowOpacity;
        if (effectiveOpacity <= 0.005f)
        {
            if (softShadow != null && lastAppliedShadowOpacity != 0f)
            {
                try { softShadow.Opacity = 0f; lastAppliedShadowOpacity = 0f; }
                catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex)) { }
            }
            return;
        }
        if (shadowHost.Margin != text.Margin) shadowHost.Margin = text.Margin;
        if (shadowHost.HorizontalAlignment != text.HorizontalAlignment) shadowHost.HorizontalAlignment = text.HorizontalAlignment;
        if (shadowHost.VerticalAlignment != text.VerticalAlignment) shadowHost.VerticalAlignment = text.VerticalAlignment;
        if (!text.IsLoaded || text.ActualWidth <= 0 || text.ActualHeight <= 0) return;
        double w = text.ActualWidth;
        double h = text.ActualHeight;
        if (double.IsNaN(shadowHost.Width) || Math.Abs(shadowHost.Width - w) > 0.5) shadowHost.Width = w;
        if (double.IsNaN(shadowHost.Height) || Math.Abs(shadowHost.Height - h) > 0.5) shadowHost.Height = h;
        try
        {
            bool created = false;
            if (softShadow == null || shadowVisual == null)
            {
                var compositor = ElementCompositionPreview.GetElementVisual(shadowHost).Compositor;
                softShadow = compositor.CreateDropShadow();
                softShadow.Color = Windows.UI.Color.FromArgb(255, 12, 20, 38);
                shadowVisual = compositor.CreateSpriteVisual();
                shadowVisual.Shadow = softShadow;
                ElementCompositionPreview.SetElementChildVisual(shadowHost, shadowVisual);
                created = true;
            }
            bool sizeChanged = created || Math.Abs(w - lastShadowW) > 0.5 || Math.Abs(h - lastShadowH) > 0.5;
            bool textChanged = created || forceMask || !string.Equals(lastShadowText, text.Text, StringComparison.Ordinal);
            if (sizeChanged)
            {
                shadowVisual.Size = new Vector2((float)w, (float)h);
                lastShadowW = w;
                lastShadowH = h;
            }
            if (sizeChanged || textChanged)
            {
                softShadow.Mask = text.GetAlphaMask();
                lastShadowText = text.Text;
            }
            if (created || MathF.Abs(lastAppliedShadowBlur - targetShadowBlur) > 0.01f)
            {
                softShadow.BlurRadius = targetShadowBlur;
                lastAppliedShadowBlur = targetShadowBlur;
            }
            if (created || MathF.Abs(lastAppliedShadowOffsetY - targetShadowOffsetY) > 0.01f)
            {
                softShadow.Offset = new Vector3(0f, targetShadowOffsetY, 0f);
                lastAppliedShadowOffsetY = targetShadowOffsetY;
            }
            if (created || MathF.Abs(lastAppliedShadowOpacity - effectiveOpacity) > 0.005f)
            {
                softShadow.Opacity = effectiveOpacity;
                lastAppliedShadowOpacity = effectiveOpacity;
            }
        }
        catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex))
        {
            if (softShadow != null)
            {
                try { softShadow.Opacity = 0f; lastAppliedShadowOpacity = 0f; } catch { }
            }
        }
    }

    double TextWidth => ActualWidth - text.Margin.Left - text.Margin.Right;

    void StopSlimStory()
    {
        if (slimStory == null) return;
        try { slimStory.Stop(); } catch { }
        slimStory = null;
    }

    void EnsureSlimText()
    {
        if (slimText != null) return;
        slimText = new TextBlock
        {
            IsHitTestVisible = false,
            Opacity = 0,
            IsTextSelectionEnabled = false
        };
        Typography.SetNumeralAlignment(slimText, FontNumeralAlignment.Tabular);
        UiTypography.Preserve(slimText);
        int idx = Children.IndexOf(text);
        Children.Insert(idx >= 0 ? idx + 1 : Children.Count, slimText);
    }

    internal void SyncSlimMetrics(bool dark)
    {
        slimDark = dark;
        if (slimText == null) return;
        if (slimText.Text != text.Text) slimText.Text = text.Text;
        if (!Equals(slimText.FontFamily, text.FontFamily)) slimText.FontFamily = text.FontFamily;
        if (Math.Abs(slimText.FontSize - text.FontSize) > 0.01) slimText.FontSize = text.FontSize;
        if (slimText.CharacterSpacing != text.CharacterSpacing) slimText.CharacterSpacing = text.CharacterSpacing;
        if (!Equals(slimText.Foreground, text.Foreground)) slimText.Foreground = text.Foreground;
        if (slimText.Margin != text.Margin) slimText.Margin = text.Margin;
        if (slimText.HorizontalAlignment != text.HorizontalAlignment) slimText.HorizontalAlignment = text.HorizontalAlignment;
        if (slimText.VerticalAlignment != text.VerticalAlignment) slimText.VerticalAlignment = text.VerticalAlignment;
        if (slimText.TextAlignment != text.TextAlignment) slimText.TextAlignment = text.TextAlignment;
        if (slimText.TextWrapping != text.TextWrapping) slimText.TextWrapping = text.TextWrapping;
        if (slimText.IsTextScaleFactorEnabled != text.IsTextScaleFactorEnabled) slimText.IsTextScaleFactorEnabled = text.IsTextScaleFactorEnabled;
        UiTypography.SetWeight(slimText, Microsoft.UI.Text.FontWeights.Light, dark);
    }

    internal void SetSlimMode(bool slim, bool dark, TimeSpan duration)
    {
        EnsureSlimText();
        bool changed = slimActive != slim;
        slimActive = slim;
        SyncSlimMetrics(dark);
        if (active != null) return;

        double normalOp = slim ? 0.0 : 1.0;
        double slimOp = slim ? 1.0 : 0.0;
        bool alreadyAtTarget = Math.Abs(text.Opacity - normalOp) <= 0.001 && Math.Abs(slimText!.Opacity - slimOp) <= 0.001;
        if (!changed && alreadyAtTarget && slimStory == null)
        {
            SyncSoftShadow();
            return;
        }

        double curNormal = text.Opacity;
        double curSlim = slimText!.Opacity;
        StopSlimStory();
        // Always commit target local values first; animations use FillBehavior.Stop so
        // completed Storyboards never hold/shadow later local Opacity writes (Show/Stop/no-anim).
        text.Opacity = normalOp;
        slimText!.Opacity = slimOp;
        if (duration <= TimeSpan.Zero || !IsLoaded || !animationSettings.AnimationsEnabled)
        {
            SyncSoftShadow();
            return;
        }

        // Use independent GPU Storyboard DoubleAnimations instead of UIElement.OpacityTransition
        // on text/shadowHost so ElementCompositionPreview.SetElementChildVisual & TextBlock.GetAlphaMask
        // never collide with WinUI 3 ScalarTransition implicit visuals (0x80070005).
        var story = new Storyboard { FillBehavior = FillBehavior.Stop };
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var normalAnim = new DoubleAnimation { From = curNormal, To = normalOp, Duration = new Duration(duration), EasingFunction = ease, FillBehavior = FillBehavior.Stop };
        Storyboard.SetTarget(normalAnim, text);
        Storyboard.SetTargetProperty(normalAnim, "Opacity");
        story.Children.Add(normalAnim);

        var slimAnim = new DoubleAnimation { From = curSlim, To = slimOp, Duration = new Duration(duration), EasingFunction = ease, FillBehavior = FillBehavior.Stop };
        Storyboard.SetTarget(slimAnim, slimText!);
        Storyboard.SetTargetProperty(slimAnim, "Opacity");
        story.Children.Add(slimAnim);

        story.Completed += (_, __) =>
        {
            if (!ReferenceEquals(slimStory, story)) return;
            try { story.Stop(); } catch { }
            slimStory = null;
            if (active == null)
            {
                text.Opacity = slimActive ? 0.0 : 1.0;
                if (slimText != null) slimText.Opacity = slimActive ? 1.0 : 0.0;
            }
            SyncSoftShadow();
        };
        slimStory = story;
        story.Begin();
        SyncSoftShadow();
    }

    internal void Show(string value, bool animate, Action? prepareLayout = null)
    {
        if (text.Text == value) return;
        Stop();
        text.Text = value;
        prepareLayout?.Invoke();
        SyncSlimMetrics(slimDark);
        SyncSoftShadow(forceMask: true);
        if (!animate || !animationSettings.AnimationsEnabled || !IsLoaded || TextWidth <= 0 ||
            string.IsNullOrWhiteSpace(value) || text.Foreground is not SolidColorBrush ink) return;

        var align = text.HorizontalAlignment == HorizontalAlignment.Center ? TextAlignment.Center
            : text.HorizontalAlignment == HorizontalAlignment.Right ? TextAlignment.Right
            : text.TextAlignment;
        var line = new RichTextBlock
        {
            Width = TextWidth, TextWrapping = text.TextWrapping, TextAlignment = align, IsTextSelectionEnabled = false,
            IsHitTestVisible = false, IsTextScaleFactorEnabled = text.IsTextScaleFactorEnabled, Opacity = 0
        };
        var paragraph = new Paragraph { TextAlignment = align };
        var glyphs = new List<(Grid Host, TextBlock Letter)>();
        var characters = StringInfo.GetTextElementEnumerator(value);
        while (characters.MoveNext())
        {
            var glyphWeight = slimActive && slimText != null ? slimText.FontWeight : text.FontWeight;
            var letter = new TextBlock
            {
                Text = characters.GetTextElement(), FontFamily = text.FontFamily, FontSize = text.FontSize,
                FontWeight = glyphWeight, Foreground = ink, CharacterSpacing = text.CharacterSpacing,
                IsTextScaleFactorEnabled = text.IsTextScaleFactorEnabled
            };
            Typography.SetNumeralAlignment(letter, FontNumeralAlignment.Tabular);
            var host = new Grid();
            host.Children.Add(letter);
            paragraph.Inlines.Add(new InlineUIContainer { Child = host });
            glyphs.Add((host, letter));
        }
        line.Blocks.Add(paragraph);
        Canvas.SetLeft(line, text.Margin.Left);
        Canvas.SetTop(line, text.Margin.Top);
        active = line;
        line.Loaded += (_, __) =>
        {
            if (active != line) return;
            try { Play(line, glyphs, ink.Color); }
            catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex)) { Stop(); }
        };
        StopSlimStory();
        text.Opacity = 0;
        if (slimText != null) slimText.Opacity = 0;
        SyncSoftShadow();
        overlay.Children.Add(line);
    }

    void Play(RichTextBlock line, List<(Grid Host, TextBlock Letter)> glyphs, Windows.UI.Color color)
    {
        var compositor = ElementCompositionPreview.GetElementVisual(line).Compositor;
        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        batch.Completed += (_, __) =>
        {
            if (active == line) Stop();
            batch.Dispose();
        };
        try
        {
            for (int index = 0; index < glyphs.Count; index++)
            {
                var (host, letter) = glyphs[index];
                if (string.IsNullOrWhiteSpace(letter.Text)) continue;
                var visual = ElementCompositionPreview.GetElementVisual(letter);
                var shadow = compositor.CreateDropShadow();
                shadow.Color = color;
                shadow.Mask = letter.GetAlphaMask();
                var blur = compositor.CreateSpriteVisual();
                blur.RelativeSizeAdjustment = Vector2.One;
                blur.Shadow = shadow;
                ElementCompositionPreview.SetElementChildVisual(host, blur);

                using var ramp = compositor.CreateScalarKeyFrameAnimation();
                ramp.Duration = TimeSpan.FromMilliseconds(120);
                ramp.DelayTime = TimeSpan.FromMilliseconds(index * 30);
                ramp.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
                ramp.InsertKeyFrame(0, 0);
                ramp.InsertKeyFrame(1, 1);
                visual.StartAnimation("Opacity", ramp);

                ramp.InsertKeyFrame(0, 6);
                ramp.InsertKeyFrame(1, 0);
                shadow.StartAnimation("BlurRadius", ramp);
                ramp.InsertKeyFrame(0, 0);
                ramp.InsertKeyFrame(.35f, .65f);
                shadow.StartAnimation("Opacity", ramp);
            }
            line.Opacity = 1;
        }
        finally { batch.End(); }
    }

    void Stop()
    {
        if (active == null) return;
        active = null;
        StopSlimStory();
        text.Opacity = slimActive ? 0.0 : 1.0;
        if (slimText != null) slimText.Opacity = slimActive ? 1.0 : 0.0;
        overlay.Children.Clear();
        SyncSoftShadow();
    }
}

internal sealed class ShadowTextHost : Grid
{
    readonly TextBlock text;
    readonly Border shadowHost = new() { IsHitTestVisible = false };
    SpriteVisual? shadowVisual;
    DropShadow? softShadow;
    float targetOpacity, targetBlur = 6f, targetOffsetY = 1f;
    double lastShadowW = -1, lastShadowH = -1;
    string? lastShadowText;
    float lastAppliedOpacity = -1f, lastAppliedBlur = -1f, lastAppliedOffsetY = -1f;

    internal ShadowTextHost(TextBlock text)
    {
        this.text = text;
        HorizontalAlignment = text.HorizontalAlignment;
        VerticalAlignment = text.VerticalAlignment;
        Children.Add(shadowHost);
        Children.Add(text);
        text.SizeChanged += (_, __) => Sync(forceMask: true);
        text.Loaded += (_, __) => Sync(forceMask: true);
        text.ActualThemeChanged += (_, __) => Sync(forceMask: true);
    }

    internal void SetSoftShadow(float opacity, float blurRadius = 6f, float offsetY = 1f)
    {
        targetOpacity = Math.Clamp(opacity, 0f, 1f);
        targetBlur = blurRadius;
        targetOffsetY = offsetY;
        Sync();
    }

    void Sync(bool forceMask = false)
    {
        if (targetOpacity <= 0.005f)
        {
            if (softShadow != null && lastAppliedOpacity != 0f)
            {
                try { softShadow.Opacity = 0f; lastAppliedOpacity = 0f; }
                catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex)) { }
            }
            return;
        }
        if (shadowHost.Margin != text.Margin) shadowHost.Margin = text.Margin;
        if (shadowHost.HorizontalAlignment != text.HorizontalAlignment) shadowHost.HorizontalAlignment = text.HorizontalAlignment;
        if (shadowHost.VerticalAlignment != text.VerticalAlignment) shadowHost.VerticalAlignment = text.VerticalAlignment;
        if (!text.IsLoaded || text.ActualWidth <= 0 || text.ActualHeight <= 0) return;
        double w = text.ActualWidth;
        double h = text.ActualHeight;
        if (double.IsNaN(shadowHost.Width) || Math.Abs(shadowHost.Width - w) > 0.5) shadowHost.Width = w;
        if (double.IsNaN(shadowHost.Height) || Math.Abs(shadowHost.Height - h) > 0.5) shadowHost.Height = h;
        try
        {
            bool created = false;
            if (softShadow == null || shadowVisual == null)
            {
                var compositor = ElementCompositionPreview.GetElementVisual(shadowHost).Compositor;
                softShadow = compositor.CreateDropShadow();
                softShadow.Color = Windows.UI.Color.FromArgb(255, 12, 20, 38);
                shadowVisual = compositor.CreateSpriteVisual();
                shadowVisual.Shadow = softShadow;
                ElementCompositionPreview.SetElementChildVisual(shadowHost, shadowVisual);
                created = true;
            }
            bool sizeChanged = created || Math.Abs(w - lastShadowW) > 0.5 || Math.Abs(h - lastShadowH) > 0.5;
            bool textChanged = created || forceMask || !string.Equals(lastShadowText, text.Text, StringComparison.Ordinal);
            if (sizeChanged)
            {
                shadowVisual.Size = new Vector2((float)w, (float)h);
                lastShadowW = w;
                lastShadowH = h;
            }
            if (sizeChanged || textChanged)
            {
                softShadow.Mask = text.GetAlphaMask();
                lastShadowText = text.Text;
            }
            if (created || MathF.Abs(lastAppliedBlur - targetBlur) > 0.01f)
            {
                softShadow.BlurRadius = targetBlur;
                lastAppliedBlur = targetBlur;
            }
            if (created || MathF.Abs(lastAppliedOffsetY - targetOffsetY) > 0.01f)
            {
                softShadow.Offset = new Vector3(0f, targetOffsetY, 0f);
                lastAppliedOffsetY = targetOffsetY;
            }
            if (created || MathF.Abs(lastAppliedOpacity - targetOpacity) > 0.005f)
            {
                softShadow.Opacity = targetOpacity;
                lastAppliedOpacity = targetOpacity;
            }
        }
        catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex))
        {
            if (softShadow != null)
            {
                try { softShadow.Opacity = 0f; lastAppliedOpacity = 0f; } catch { }
            }
        }
    }
}
