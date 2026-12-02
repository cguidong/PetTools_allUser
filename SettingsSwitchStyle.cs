using System;
using System.Numerics;
using Microsoft.UI.Xaml.Input;
using LiquidGlassWinUI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace OffWorkWidget.WinUI;

// Retain native ToggleSwitch keyboard, click, and automation behavior while
// driving knob Translation, track Opacity, and pressed Liquid Glass morph
// directly on the Composition layer so WinUI VisualStates can never desync or stick.
internal static class SettingsSwitchStyle
{
    const double KnobOnOffset = 20;

    internal static ToggleSwitch Create(bool isOn)
    {
        var resources = (ResourceDictionary)XamlReader.Load(TemplateResources);
        var toggle = new ToggleSwitch
        {
            IsOn = isOn, OnContent = "", OffContent = "", MinWidth = 0,
            Width = 54, Height = 32, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center, Resources = resources,
            Template = (ControlTemplate)resources["SettingsSwitchTemplate"],
            FocusVisualMargin = new Thickness(-3), UseSystemFocusVisuals = true
        };

        FrameworkElement? rootEl = null;
        FrameworkElement? knob = null;
        FrameworkElement? knobVisual = null;
        FrameworkElement? whiteKnob = null;
        FrameworkElement? glassKnob = null;
        FrameworkElement? knobShadow = null;
        Microsoft.UI.Xaml.Shapes.Rectangle? track = null;
        bool pointerActive = false;
        uint activePointerId = 0;
        bool dragging = false;
        bool dragMoved = false;
        bool releasingCapture = false;
        double pressStartX = 0;
        double lastDx = 0;
        double dragStartX = isOn ? KnobOnOffset : 0;
        double dragX = isOn ? KnobOnOffset : 0;

        var uiAnim = new Windows.UI.ViewManagement.UISettings();
        var trackFade = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(130) };
        var knobSlide = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(150) };
        var pressFade = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(120) };
        var pressScale = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(120) };

        void ApplyVisuals(bool animate, double? overrideX = null)
        {
            bool allowAnim = animate && uiAnim.AnimationsEnabled;
            double x = Math.Clamp(overrideX ?? (toggle.IsOn ? KnobOnOffset : 0), 0, KnobOnOffset);
            if (track != null)
            {
                track.OpacityTransition = allowAnim ? trackFade : null;
                track.Opacity = x / KnobOnOffset;
            }
            if (knob != null)
            {
                knob.TranslationTransition = allowAnim ? knobSlide : null;
                knob.Translation = new Vector3((float)x, 0f, 0f);
            }
        }

        static bool CanUseGlassKnob() =>
            HardwareCapabilityProbe.Current.HasHardwareGpu && string.IsNullOrEmpty(LiquidGlassBrush.LastError);

        void EnsureGlassBrush()
        {
            if (!CanUseGlassKnob()) return;
            if (glassKnob is Border glass && glass.Background is not LiquidGlassBrush)
                glass.Background = new LiquidGlassBrush
                {
                    BlurAmount = 0, RefThickness = 6, RefFactor = 1.3, RefDispersion = 0,
                    ShapeRadius = 1, ShapeRoundness = 2, GlareFactor = 45, GlareRange = 65, GlareHardness = 0, GlareConvergence = 25, GlareOppositeFactor = 55,
                    RefFresnelRange = 32, RefFresnelHardness = 0, RefFresnelFactor = 8, TintA = 0
                };
        }

        void ApplyPressedVisual(bool pressed, bool animate)
        {
            bool allowAnim = animate && uiAnim.AnimationsEnabled;
            bool useGlass = pressed && CanUseGlassKnob();
            if (useGlass) EnsureGlassBrush();
            if (whiteKnob != null)
            {
                whiteKnob.OpacityTransition = allowAnim ? pressFade : null;
                whiteKnob.Opacity = useGlass ? 0.0 : 1.0;
            }
            if (glassKnob != null)
            {
                glassKnob.OpacityTransition = allowAnim ? pressFade : null;
                glassKnob.Opacity = useGlass ? 1.0 : 0.0;
            }
            if (knobShadow != null)
            {
                knobShadow.OpacityTransition = allowAnim ? pressFade : null;
                knobShadow.Opacity = pressed ? 0.3 : 1.0;
            }
            if (knobVisual != null)
            {
                knobVisual.CenterPoint = new Vector3(15f, 10f, 0f);
                knobVisual.ScaleTransition = allowAnim ? pressScale : null;
                knobVisual.Scale = pressed ? new Vector3(1.5f, 1.6f, 1f) : Vector3.One;
            }
        }

        void OnPointerPressed(object sender, PointerRoutedEventArgs args)
        {
            if (rootEl == null || !toggle.IsEnabled) return;
            var pt = args.GetCurrentPoint(rootEl);
            if (!pt.Properties.IsLeftButtonPressed && args.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse)
                return;
            args.Handled = true;
            pointerActive = true;
            activePointerId = args.Pointer.PointerId;
            dragging = false;
            dragMoved = false;
            pressStartX = pt.Position.X;
            lastDx = 0;
            dragStartX = toggle.IsOn ? KnobOnOffset : 0;
            dragX = dragStartX;
            try { rootEl.CapturePointer(args.Pointer); } catch { }
            ApplyPressedVisual(pressed: true, animate: true);
        }

        void OnPointerMoved(object sender, PointerRoutedEventArgs args)
        {
            if (!pointerActive || rootEl == null || args.Pointer.PointerId != activePointerId) return;
            args.Handled = true;
            double dx = args.GetCurrentPoint(rootEl).Position.X - pressStartX;
            lastDx = dx;
            if (!dragMoved && Math.Abs(dx) >= 6.0)
            {
                dragMoved = true;
                dragging = true;
            }
            if (!dragMoved) return;
            dragX = Math.Clamp(dragStartX + dx, 0, KnobOnOffset);
            ApplyVisuals(animate: false, overrideX: dragX);
        }

        void FinishPointer(PointerRoutedEventArgs args, bool canceled)
        {
            if (releasingCapture || !pointerActive || args.Pointer.PointerId != activePointerId) return;
            args.Handled = true;
            bool wasDragged = dragMoved;
            double totalDx = lastDx;
            double finalDragX = dragX;
            pointerActive = false;
            dragging = false;
            dragMoved = false;
            releasingCapture = true;
            try { rootEl?.ReleasePointerCapture(args.Pointer); } catch { }
            finally { releasingCapture = false; }
            ApplyPressedVisual(pressed: false, animate: true);
            if (!canceled && rootEl != null)
            {
                bool target;
                if (!wasDragged || Math.Abs(totalDx) < 10.0)
                {
                    // Treat crisp clicks and tiny hand-drift clicks (<10px) as a direct toggle
                    // as long as release stays within a forgiving hit margin around the switch.
                    var rel = args.GetCurrentPoint(rootEl).Position;
                    bool inHitZone = rel.X >= -24 && rel.X <= rootEl.ActualWidth + 24 &&
                                     rel.Y >= -24 && rel.Y <= rootEl.ActualHeight + 24;
                    target = inHitZone ? !toggle.IsOn : toggle.IsOn;
                }
                else
                {
                    target = finalDragX >= KnobOnOffset * 0.5;
                }
                if (toggle.IsOn != target)
                    toggle.IsOn = target;
            }
            ApplyVisuals(animate: true);
        }

        PointerEventHandler pressedHandler = OnPointerPressed;
        PointerEventHandler movedHandler = OnPointerMoved;
        PointerEventHandler releasedHandler = (_, args) => FinishPointer(args, canceled: false);
        PointerEventHandler canceledHandler = (_, args) => FinishPointer(args, canceled: true);

        void Detach()
        {
            if (rootEl != null)
            {
                rootEl.RemoveHandler(UIElement.PointerPressedEvent, pressedHandler);
                rootEl.RemoveHandler(UIElement.PointerMovedEvent, movedHandler);
                rootEl.RemoveHandler(UIElement.PointerReleasedEvent, releasedHandler);
                rootEl.RemoveHandler(UIElement.PointerCanceledEvent, canceledHandler);
                rootEl.RemoveHandler(UIElement.PointerCaptureLostEvent, canceledHandler);
            }
            if (glassKnob is Border glass && glass.Background != null)
                glass.Background = null;
            rootEl = null;
            knob = null;
            knobVisual = null;
            whiteKnob = null;
            glassKnob = null;
            knobShadow = null;
            track = null;
            pointerActive = false;
            dragging = false;
            dragMoved = false;
            releasingCapture = false;
        }

        void EnsureAttached(bool forceReattach = false)
        {
            if (rootEl != null && !forceReattach) return;
            toggle.ApplyTemplate();
            if (VisualTreeHelper.GetChildrenCount(toggle) == 0) return;
            var root = (FrameworkElement)VisualTreeHelper.GetChild(toggle, 0);
            Detach();
            rootEl = root;
            knob = root.FindName("SwitchKnob") as FrameworkElement;
            knobVisual = root.FindName("KnobVisual") as FrameworkElement;
            whiteKnob = root.FindName("WhiteKnob") as FrameworkElement;
            glassKnob = root.FindName("GlassKnob") as FrameworkElement;
            knobShadow = root.FindName("KnobShadow") as FrameworkElement;
            track = root.FindName("SwitchKnobBounds") as Microsoft.UI.Xaml.Shapes.Rectangle;
            root.AddHandler(UIElement.PointerPressedEvent, pressedHandler, true);
            root.AddHandler(UIElement.PointerMovedEvent, movedHandler, true);
            root.AddHandler(UIElement.PointerReleasedEvent, releasedHandler, true);
            root.AddHandler(UIElement.PointerCanceledEvent, canceledHandler, true);
            root.AddHandler(UIElement.PointerCaptureLostEvent, canceledHandler, true);
            ApplyVisuals(animate: false);
            ApplyPressedVisual(pressed: false, animate: false);
        }

        toggle.Toggled += (_, __) =>
        {
            EnsureAttached();
            if (!dragging) ApplyVisuals(animate: true);
        };
        toggle.IsEnabledChanged += (_, __) =>
        {
            if (!toggle.IsEnabled)
            {
                pointerActive = false;
                dragging = false;
                dragMoved = false;
                ApplyPressedVisual(pressed: false, animate: false);
            }
        };
        toggle.Unloaded += (_, __) => Detach();
        toggle.Loaded += (_, __) => EnsureAttached(forceReattach: true);
        toggle.SizeChanged += (_, __) => { if (rootEl == null && toggle.ActualWidth > 0) EnsureAttached(); };
        toggle.PointerEntered += (_, __) => { if (rootEl == null) EnsureAttached(); EnsureGlassBrush(); };
        return toggle;
    }

    const string TemplateResources = """
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <ResourceDictionary.ThemeDictionaries>
    <ResourceDictionary x:Key="Light"><SolidColorBrush x:Key="SettingsSwitchOff" Color="#FFC5C5C8" /></ResourceDictionary>
    <ResourceDictionary x:Key="Dark"><SolidColorBrush x:Key="SettingsSwitchOff" Color="#FF5C5C60" /></ResourceDictionary>
    <ResourceDictionary x:Key="Default"><SolidColorBrush x:Key="SettingsSwitchOff" Color="#FF5C5C60" /></ResourceDictionary>
  </ResourceDictionary.ThemeDictionaries>
  <ControlTemplate x:Key="SettingsSwitchTemplate" TargetType="ToggleSwitch">
    <Grid x:Name="SwitchRoot" Width="54" Height="32" Background="Transparent">
      <VisualStateManager.VisualStateGroups>
        <VisualStateGroup x:Name="CommonStates">
          <VisualStateGroup.Transitions><VisualTransition GeneratedDuration="0:0:0.16" /></VisualStateGroup.Transitions>
          <VisualState x:Name="Normal" />
          <VisualState x:Name="PointerOver" />
          <VisualState x:Name="Pressed" />
          <VisualState x:Name="Disabled"><VisualState.Setters><Setter Target="SwitchRoot.Opacity" Value="0.45" /></VisualState.Setters></VisualState>
        </VisualStateGroup>
        <VisualStateGroup x:Name="ToggleStates">
          <VisualState x:Name="Off" />
          <VisualState x:Name="Dragging" />
          <VisualState x:Name="On" />
        </VisualStateGroup>
      </VisualStateManager.VisualStateGroups>
      <Grid x:Name="SwitchAreaGrid" Height="24" VerticalAlignment="Center" Background="Transparent" Control.IsTemplateFocusTarget="True">
        <Border x:Name="OuterBorder" Width="54" Height="24" CornerRadius="12" Background="{ThemeResource SettingsSwitchOff}" />
        <Rectangle x:Name="SwitchKnobBounds" Width="54" Height="24" RadiusX="12" RadiusY="12" Fill="#FF34C759" Opacity="0" />
        <Grid x:Name="SwitchKnob" Width="34" Height="24" HorizontalAlignment="Left">
          <Grid x:Name="KnobVisual" Width="30" Height="20">
            <Border x:Name="KnobShadow" CornerRadius="10" Background="#18000000" Margin="0,1,0,-1" />
            <Border x:Name="GlassKnob" CornerRadius="10" Opacity="0" />
            <Border x:Name="WhiteKnob" CornerRadius="10" Background="White" />
          </Grid>
        </Grid>
        <Thumb x:Name="SwitchThumb" IsHitTestVisible="False" AutomationProperties.AccessibilityView="Raw">
          <Thumb.Template><ControlTemplate TargetType="Thumb"><Rectangle Fill="Transparent" /></ControlTemplate></Thumb.Template>
        </Thumb>
      </Grid>
    </Grid>
  </ControlTemplate>
</ResourceDictionary>
""";
}
