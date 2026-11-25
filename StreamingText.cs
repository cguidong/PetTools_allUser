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

namespace OffWorkWidget.WinUI;

internal sealed class StreamingText : Grid
{
    readonly TextBlock text;
    readonly Border shadowHost = new() { IsHitTestVisible = false };
    readonly Canvas overlay = new() { IsHitTestVisible = false };
    readonly Windows.UI.ViewManagement.UISettings animationSettings = new();
    RichTextBlock? active;
    SpriteVisual? shadowVisual;
    DropShadow? softShadow;
    float targetShadowOpacity, targetShadowBlur = 9f, targetShadowOffsetY = 1.5f;

    internal StreamingText(TextBlock text)
    {
        this.text = text;
        Children.Add(shadowHost);
        Children.Add(text);
        Children.Add(overlay);
        Unloaded += (_, __) => Stop();
        SizeChanged += (_, __) => { if (active != null) active.Width = Math.Max(0, TextWidth); SyncSoftShadow(); };
        text.SizeChanged += (_, __) => SyncSoftShadow();
        text.Loaded += (_, __) => SyncSoftShadow();
        text.ActualThemeChanged += (_, __) => SyncSoftShadow();
    }

    internal void SetSoftShadow(float opacity, float blurRadius = 9f, float offsetY = 1.5f)
    {
        targetShadowOpacity = Math.Clamp(opacity, 0f, 1f);
        targetShadowBlur = blurRadius;
        targetShadowOffsetY = offsetY;
        SyncSoftShadow();
    }

    void SyncSoftShadow()
    {
        if (targetShadowOpacity <= 0.005f || active != null)
        {
            if (softShadow != null) softShadow.Opacity = 0f;
            return;
        }
        if (shadowHost.Margin != text.Margin) shadowHost.Margin = text.Margin;
        if (shadowHost.HorizontalAlignment != text.HorizontalAlignment) shadowHost.HorizontalAlignment = text.HorizontalAlignment;
        if (shadowHost.VerticalAlignment != text.VerticalAlignment) shadowHost.VerticalAlignment = text.VerticalAlignment;
        if (!text.IsLoaded || text.ActualWidth <= 0 || text.ActualHeight <= 0) return;
        if (double.IsNaN(shadowHost.Width) || Math.Abs(shadowHost.Width - text.ActualWidth) > 0.5) shadowHost.Width = text.ActualWidth;
        if (double.IsNaN(shadowHost.Height) || Math.Abs(shadowHost.Height - text.ActualHeight) > 0.5) shadowHost.Height = text.ActualHeight;
        try
        {
            if (softShadow == null || shadowVisual == null)
            {
                var compositor = ElementCompositionPreview.GetElementVisual(shadowHost).Compositor;
                softShadow = compositor.CreateDropShadow();
                softShadow.Color = Windows.UI.Color.FromArgb(255, 12, 20, 38);
                shadowVisual = compositor.CreateSpriteVisual();
                shadowVisual.Shadow = softShadow;
                ElementCompositionPreview.SetElementChildVisual(shadowHost, shadowVisual);
            }
            shadowVisual.Size = new Vector2((float)text.ActualWidth, (float)text.ActualHeight);
            softShadow.Mask = text.GetAlphaMask();
            softShadow.BlurRadius = targetShadowBlur;
            softShadow.Offset = new Vector3(0f, targetShadowOffsetY, 0f);
            softShadow.Opacity = targetShadowOpacity;
        }
        catch (Exception ex) when (ex is COMException || ex is InvalidOperationException || ex is ArgumentException)
        {
            if (softShadow != null) softShadow.Opacity = 0f;
        }
    }

    double TextWidth => ActualWidth - text.Margin.Left - text.Margin.Right;

    internal void Show(string value, bool animate, Action? prepareLayout = null)
    {
        if (text.Text == value) return;
        Stop();
        text.Text = value;
        prepareLayout?.Invoke();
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
            var letter = new TextBlock
            {
                Text = characters.GetTextElement(), FontFamily = text.FontFamily, FontSize = text.FontSize,
                FontWeight = text.FontWeight, Foreground = ink, CharacterSpacing = text.CharacterSpacing,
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
            catch (Exception ex) when (ex is COMException || ex is InvalidOperationException || ex is ArgumentException) { Stop(); }
        };
        text.Opacity = 0;
        if (softShadow != null) softShadow.Opacity = 0f;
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
        text.Opacity = 1;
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

    internal ShadowTextHost(TextBlock text)
    {
        this.text = text;
        HorizontalAlignment = text.HorizontalAlignment;
        VerticalAlignment = text.VerticalAlignment;
        Children.Add(shadowHost);
        Children.Add(text);
        text.SizeChanged += (_, __) => Sync();
        text.Loaded += (_, __) => Sync();
        text.ActualThemeChanged += (_, __) => Sync();
    }

    internal void SetSoftShadow(float opacity, float blurRadius = 6f, float offsetY = 1f)
    {
        targetOpacity = Math.Clamp(opacity, 0f, 1f);
        targetBlur = blurRadius;
        targetOffsetY = offsetY;
        Sync();
    }

    void Sync()
    {
        if (targetOpacity <= 0.005f)
        {
            if (softShadow != null) softShadow.Opacity = 0f;
            return;
        }
        if (shadowHost.Margin != text.Margin) shadowHost.Margin = text.Margin;
        if (shadowHost.HorizontalAlignment != text.HorizontalAlignment) shadowHost.HorizontalAlignment = text.HorizontalAlignment;
        if (shadowHost.VerticalAlignment != text.VerticalAlignment) shadowHost.VerticalAlignment = text.VerticalAlignment;
        if (!text.IsLoaded || text.ActualWidth <= 0 || text.ActualHeight <= 0) return;
        if (double.IsNaN(shadowHost.Width) || Math.Abs(shadowHost.Width - text.ActualWidth) > 0.5) shadowHost.Width = text.ActualWidth;
        if (double.IsNaN(shadowHost.Height) || Math.Abs(shadowHost.Height - text.ActualHeight) > 0.5) shadowHost.Height = text.ActualHeight;
        try
        {
            if (softShadow == null || shadowVisual == null)
            {
                var compositor = ElementCompositionPreview.GetElementVisual(shadowHost).Compositor;
                softShadow = compositor.CreateDropShadow();
                softShadow.Color = Windows.UI.Color.FromArgb(255, 12, 20, 38);
                shadowVisual = compositor.CreateSpriteVisual();
                shadowVisual.Shadow = softShadow;
                ElementCompositionPreview.SetElementChildVisual(shadowHost, shadowVisual);
            }
            shadowVisual.Size = new Vector2((float)text.ActualWidth, (float)text.ActualHeight);
            softShadow.Mask = text.GetAlphaMask();
            softShadow.BlurRadius = targetBlur;
            softShadow.Offset = new Vector3(0f, targetOffsetY, 0f);
            softShadow.Opacity = targetOpacity;
        }
        catch (Exception ex) when (ex is COMException || ex is InvalidOperationException || ex is ArgumentException)
        {
            if (softShadow != null) softShadow.Opacity = 0f;
        }
    }
}
