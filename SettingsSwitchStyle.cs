using System;
using System.Numerics;
using Microsoft.UI.Xaml.Controls.Primitives;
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
        Thumb? thumb = null;
        bool pointerActive = false;
        uint activePointerId = 0;
        bool dragging = false;
        bool dragMoved = false;
        bool switchingCapture = false;
        double pressStartX = 0;
        double dragStartX = isOn ? KnobOnOffset : 0;
        double dragX = isOn ? KnobOnOffset : 0;

        var trackFade = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(150) };
        var knobSlide = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(180) };
        var pressFade = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(160) };
        var pressScale = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(160) };

        void ApplyVisuals(bool animate, double? overrideX = null)
        {
            double x = Math.Clamp(overrideX ?? (toggle.IsOn ? KnobOnOffset : 0), 0, KnobOnOffset);
            if (track != null)
            {
                track.OpacityTransition = animate ? trackFade : null;
                track.Opacity = x / KnobOnOffset;
            }
            if (knob != null)
            {
                knob.TranslationTransition = animate ? knobSlide : null;
                knob.Translation = new Vector3((float)x, 0f, 0f);
            }
        }

        void ApplyPressedVisual(bool pressed, bool animate)
        {
            if (whiteKnob != null)
            {
                whiteKnob.OpacityTransition = animate ? pressFade : null;
                whiteKnob.Opacity = pressed ? 0.0 : 1.0;
            }
            if (glassKnob != null)
            {
                glassKnob.OpacityTransition = animate ? pressFade : null;
                glassKnob.Opacity = pressed ? 1.0 : 0.0;
            }
            if (knobShadow != null)
            {
                knobShadow.OpacityTransition = animate ? pressFade : null;
                knobShadow.Opacity = pressed ? 0.3 : 1.0;
            }
            if (knobVisual != null)
            {
                knobVisual.CenterPoint = new Vector3(15f, 10f, 0f);
                knobVisual.ScaleTransition = animate ? pressScale : null;
                knobVisual.Scale = pressed ? new Vector3(1.5f, 1.6f, 1f) : Vector3.One;
            }
        }

        void OnPointerPressed(object sender, PointerRoutedEventArgs args)
        {
            if (rootEl == null || !toggle.IsEnabled) return;
            var pt = args.GetCurrentPoint(rootEl);
            if (!pt.Properties.IsLeftButtonPressed && args.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse)
                return;
            pointerActive = true;
            activePointerId = args.Pointer.PointerId;
            dragging = false;
            dragMoved = false;
            pressStartX = pt.Position.X;
            dragStartX = toggle.IsOn ? KnobOnOffset : 0;
            dragX = dragStartX;
            ApplyPressedVisual(pressed: true, animate: true);
        }

        void OnPointerMoved(object sender, PointerRoutedEventArgs args)
        {
            if (!pointerActive || rootEl == null || args.Pointer.PointerId != activePointerId) return;
            double dx = args.GetCurrentPoint(rootEl).Position.X - pressStartX;
            if (!dragMoved && Math.Abs(dx) >= 7.0)
            {
                dragMoved = true;
                dragging = true;
                // Cancel native Thumb click-toggle so a small drag never double-fires Toggled on release.
                switchingCapture = true;
                try
                {
                    if (thumb != null && thumb.IsDragging) thumb.CancelDrag();
                    rootEl.CapturePointer(args.Pointer);
                }
                finally { switchingCapture = false; }
            }
            if (!dragMoved) return;
            dragX = Math.Clamp(dragStartX + dx, 0, KnobOnOffset);
            ApplyVisuals(animate: false, overrideX: dragX);
        }

        void FinishPointer(PointerRoutedEventArgs args, bool canceled)
        {
            if (switchingCapture || !pointerActive || args.Pointer.PointerId != activePointerId) return;
            bool wasDragged = dragMoved;
            bool dragTarget = dragX >= KnobOnOffset * 0.5;
            pointerActive = false;
            dragging = false;
            dragMoved = false;
            ApplyPressedVisual(pressed: false, animate: true);
            if (wasDragged)
            {
                switchingCapture = true;
                try { rootEl?.ReleasePointerCapture(args.Pointer); }
                finally { switchingCapture = false; }
                if (!canceled && toggle.IsOn != dragTarget)
                    toggle.IsOn = dragTarget;
                ApplyVisuals(animate: true);
            }
            else
            {
                // Native click release toggles IsOn in this input turn; sync to its final value.
                toggle.DispatcherQueue?.TryEnqueue(() =>
                {
                    if (!dragging) ApplyVisuals(animate: true);
                });
            }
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
            rootEl = null;
            knob = null;
            knobVisual = null;
            whiteKnob = null;
            glassKnob = null;
            knobShadow = null;
            track = null;
            thumb = null;
            pointerActive = false;
            dragging = false;
            dragMoved = false;
            switchingCapture = false;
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
            thumb = root.FindName("SwitchThumb") as Thumb;
            root.AddHandler(UIElement.PointerPressedEvent, pressedHandler, true);
            root.AddHandler(UIElement.PointerMovedEvent, movedHandler, true);
            root.AddHandler(UIElement.PointerReleasedEvent, releasedHandler, true);
            root.AddHandler(UIElement.PointerCanceledEvent, canceledHandler, true);
            root.AddHandler(UIElement.PointerCaptureLostEvent, canceledHandler, true);
            ApplyVisuals(animate: false);
            ApplyPressedVisual(pressed: false, animate: false);
            if (glassKnob is Border glass && glass.Background is not LiquidGlassBrush)
                glass.Background = new LiquidGlassBrush
                {
                    BlurAmount = 0, RefThickness = 6, RefFactor = 1.3, RefDispersion = 0,
                    ShapeRadius = 1, ShapeRoundness = 2, GlareFactor = 45, GlareRange = 65, GlareHardness = 0, GlareConvergence = 25, GlareOppositeFactor = 55,
                    RefFresnelRange = 32, RefFresnelHardness = 0, RefFresnelFactor = 8, TintA = 0
                };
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
        toggle.PointerEntered += (_, __) => { if (rootEl == null) EnsureAttached(); };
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
        <Thumb x:Name="SwitchThumb" AutomationProperties.AccessibilityView="Raw">
          <Thumb.Template><ControlTemplate TargetType="Thumb"><Rectangle Fill="Transparent" /></ControlTemplate></Thumb.Template>
        </Thumb>
      </Grid>
    </Grid>
  </ControlTemplate>
</ResourceDictionary>
""";
}
