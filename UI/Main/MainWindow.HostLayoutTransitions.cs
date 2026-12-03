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
    void RememberWindowPosition()
    {
        // Temporary backing windows used by layout/scale previews aren't the
        // user's visible card position. Those paths already track their target.
        if (layoutHostActive || scalePreviewHostActive) return;
        settings.X = native.Position.X;
        settings.Y = native.Position.Y;
        RecordCurrentTopologyPosition(settings.X, settings.Y);
    }

    void BeginScalePreviewHost()
    {
        if (transitionCoordinator.IsActive(WidgetHostTransitionKind.SalaryLayout))
            transitionCoordinator.AbortActive();
        EnsureRenderEraseMonitor();
        if (!desktopSource.TryGetHostRenderBounds(out int x, out int y, out int width, out int height)) return;
        scalePreviewInsetX = x - native.Position.X; scalePreviewInsetY = y - native.Position.Y;
        scalePreviewInsetWidth = native.Size.Width - width; scalePreviewInsetHeight = native.Size.Height - height;
        scalePreviewWidth = native.Size.Width; scalePreviewHeight = native.Size.Height;
        scalePreviewHostActive = true; preparingScalePreviewHost = true; scalePreviewRevealPending = true; scalePreviewRevealFrames = 2;
        // Keep the filled crop until the enlarged viewport has a covering scene.
        desktopSource.BeginVisualDrag(x, y, width, height, renderImmediately: false);
        try
        {
            // Reserve rounding headroom; keep this host until the preview closes.
            double dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
            native.Resize(new SizeInt32((int)Math.Ceiling((Math.Max(368, shownWidgetWidth) + 96) * 1.5 * ScaleReference * dpi),
                (int)Math.Ceiling(WidgetLogicalHeight * 1.5 * ScaleReference * dpi)));
            ClearTransparentHostBackground();
            UpdateScalePreviewViewport(scalePreviewWidth, scalePreviewHeight);
        }
        finally { preparingScalePreviewHost = false; }
    }

    void EndScalePreviewHost()
    {
        scalePreviewSettleTimer?.Stop();
        scalePreviewThrottleTimer?.Stop();
        pendingScalePreview = null;
        if (!scalePreviewHostActive) return;
        scalePreviewHostActive = false; scalePreviewSettled = false; scalePreviewRevealPending = false;
        desktopSource.EndVisualDrag();
    }

    void UpdateScalePreviewBounds(bool rendering = false)
    {
        if (!scalePreviewHostActive || preparingScalePreviewHost) return;
        // Let XAML submit its new outline before exposing the initialized spare host.
        if (rendering && scalePreviewRevealPending && --scalePreviewRevealFrames <= 0)
        {
            scalePreviewRevealPending = false;
            UpdateSurfaceClip();
        }
        if (desktopSource.TryGetHostRenderBounds(out int x, out int y, out _, out _))
        {
            int boundW = scalePreviewWidth;
            if (petTransitionActive && petTransTargetW > petTransStartW)
                boundW = Math.Max(boundW, (int)Math.Ceiling(petTransTargetW * (Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0) * PhysicalScale));
            if (stealthTransitionActive && stealthTransTargetW > stealthTransStartW)
                boundW = Math.Max(boundW, (int)Math.Ceiling(stealthTransTargetW * (Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0) * PhysicalScale));
            desktopSource.UpdateVisualBounds(x, y, Math.Max(1, boundW - scalePreviewInsetWidth),
                Math.Max(1, scalePreviewHeight - scalePreviewInsetHeight));
        }
    }

    void UpdateScalePreviewViewport(int width, int height)
    {
        if (preparingScalePreviewHost) return;
        bool hostGrew = false;
        if (width > native.Size.Width || height > native.Size.Height)
        {
            // Rounded font metrics can make a salary row slightly wider than the
            // original maximum reservation. Grow once, with spare pixels still clipped.
            preparingScalePreviewHost = true;
            try
            {
                native.Resize(new SizeInt32(Math.Max(width, native.Size.Width), Math.Max(height, native.Size.Height)));
                ClearTransparentHostBackground();
                hostGrew = true;
            }
            finally { preparingScalePreviewHost = false; }
        }
        double dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
        int renderWidth = Math.Max(1, width - scalePreviewInsetWidth);
        int renderHeight = Math.Max(1, height - scalePreviewInsetHeight);
        if (scalePreviewWidth == width && scalePreviewHeight == height &&
            scaleViewportDpi == dpi && scaleViewportScale == PhysicalScale &&
            surface.Width == renderWidth / dpi && surface.Height == renderHeight / dpi &&
            card.Width == surface.Width && card.Height == surface.Height)
        {
            UpdateScalePreviewBounds();
            return;
        }
        scalePreviewWidth = width; scalePreviewHeight = height;
        scaleViewportDpi = dpi; scaleViewportScale = PhysicalScale;
        pixelScale = dpi * PhysicalScale;
        SetRenderGeometry(renderWidth, renderHeight, dpi, PhysicalScale);
        UpdateScalePreviewBounds();
        desktopSource.SynchronizeVisualFrame();
        if (hostGrew) UpdateSurfaceClip();
    }

    void ToggleSalaryLayout()
    {
        if (exiting || disposed) return;
        if (isDragging) EndDrag(null);
        StopPetTransition();
        StopStealthTransition();
        if (scalePreviewHostActive)
        {
            EndScalePreviewHost();
            double curDpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
            int curW = (int)Math.Ceiling(WidgetLogicalWidth * curDpi * PhysicalScale);
            int curH = (int)Math.Ceiling(WidgetLogicalHeight * curDpi * PhysicalScale);
            EnsureRenderEraseMonitor();
            SetRenderGeometry(curW, curH, curDpi, PhysicalScale);
            native.Resize(new SizeInt32(curW, curH));
            ClearTransparentHostBackground();
            UpdateRenderViewport();
        }
        layoutStartProgress = layoutTransitionActive ? layoutProgress : settings.ShowSalaryLayout ? 1 : 0;
        layoutStartWidth = layoutHostActive ? layoutCurrentWidth : native.Size.Width;
        layoutStartX = layoutHostActive ? layoutCurrentX : native.Position.X;
        settings.ShowSalaryLayout = !settings.ShowSalaryLayout;
        if (!settings.ShowSalaryLayout) settings.HideAmount = true;
        shownWidgetWidth = 368;
        layoutTransitionActive = uiSettings.AnimationsEnabled;
        layoutProgress = layoutStartProgress;
        layoutFrameCount = 0; layoutLastFrameAt = 0;
        // Refresh calculates the target geometry without resizing during the transition.
        Refresh();
        if (GlassProfile.Enabled)
            GlassProfile.Event($"layout-toggle show={settings.ShowSalaryLayout} startProgress={layoutStartProgress:F3} startWidth={layoutStartWidth} target={layoutTargetWidth}");
        if (layoutTransitionActive)
        {
            transitionCoordinator.Begin(WidgetHostTransitionKind.SalaryLayout, CompleteLayoutTransition);
            var area = DisplayArea.GetFromPoint(new PointInt32(layoutStartX + layoutStartWidth / 2, native.Position.Y + native.Size.Height / 2), DisplayAreaFallback.Nearest).WorkArea;
            layoutTargetX = Math.Clamp(layoutStartX, area.X, Math.Max(area.X, area.X + area.Width - layoutTargetWidth));
            settings.X = layoutTargetX;
            try
            {
                BeginLayoutHost();
                layoutTransitionClock.Restart(); UpdateLayoutTransition();
                CompositionTarget.Rendering -= AnimateLayoutTransition;
                if (layoutTransitionActive) CompositionTarget.Rendering += AnimateLayoutTransition;
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex.Message);
                layoutTransitionActive = false; layoutTransitionClock.Stop(); CompositionTarget.Rendering -= AnimateLayoutTransition;
                transitionCoordinator.Complete(WidgetHostTransitionKind.SalaryLayout);
                if (!statsWishMode) salaryArea.Opacity = 1;
                FinishLayoutHost(); Refresh();
            }
        }
        Save();
    }

    void RunSmokeLayoutCycle()
    {
        int ticks = 0;
        GlassProfile.Event("smoke-layout-start");
        cycleTimer = DispatcherQueue.CreateTimer();
        cycleTimer.Interval = TimeSpan.FromMilliseconds(1000);
        cycleTimer.Tick += (_, __) =>
        {
            if (disposed || exiting || ++ticks > 20) { cycleTimer.Stop(); GlassProfile.Event("smoke-layout-end"); return; }
            ToggleSalaryLayout();
        };
        cycleTimer.Start();
    }

    void RunSmokeScaleCycle()
    {
        int step = 0;
        GlassProfile.Event("smoke-scale-start");
        cycleTimer = DispatcherQueue.CreateTimer();
        cycleTimer.Interval = TimeSpan.FromMilliseconds(smokeScaleFast ? 5 : 33);
        cycleTimer.Tick += (_, __) =>
        {
            if (disposed || exiting || ++step > 240) { cycleTimer.Stop(); GlassProfile.Event("smoke-scale-end"); return; }
            PreviewScale(1.125 + 0.375 * Math.Sin(step * Math.PI * 4 / 240.0));
        };
        cycleTimer.Start();
    }

    void AnimateLayoutTransition(object? sender, object args)
    {
        try { UpdateLayoutTransition(); }
        catch (Exception ex)
        {
            App.RecordFailure(ex);
            if (!disposed) CompleteLayoutTransition();
        }
        if (!layoutTransitionActive || disposed) CompositionTarget.Rendering -= AnimateLayoutTransition;
    }

    void UpdateLayoutTransition()
    {
        if (!layoutTransitionActive || disposed) return;
        long frameStarted = GlassProfile.Timestamp();
        int unionLeft = Math.Min(layoutStartX, layoutTargetX);
        int unionWidth = Math.Max(layoutStartX + layoutStartWidth, layoutTargetX + layoutTargetWidth) - unionLeft;
        bool holdingReveal = layoutFrameCount < 2;
        if (!holdingReveal && layoutWaitingBackdrop)
        {
            bool unionCovered = desktopSource.AtlasCovers(unionLeft + layoutInsetX, native.Position.Y + layoutInsetY,
                Math.Max(1, unionWidth - layoutInsetWidth), Math.Max(1, layoutTargetHeight - layoutInsetHeight));
            if (unionCovered || layoutTransitionClock.Elapsed.TotalMilliseconds >= 90.0)
            {
                layoutWaitingBackdrop = false;
                layoutTransitionClock.Restart();
            }
            else
            {
                desktopSource.Capture();
                holdingReveal = true;
            }
        }
        double time = holdingReveal ? 0 : uiSettings.AnimationsEnabled ? Math.Clamp(layoutTransitionClock.Elapsed.TotalMilliseconds / 220, 0, 1) : 1;
        double eased = 1 - Math.Pow(1 - time, 3);
        layoutProgress = layoutStartProgress + ((settings.ShowSalaryLayout ? 1 : 0) - layoutStartProgress) * eased;
        statsRow.ColumnDefinitions[2].Width = layoutProgress > 0 ? new GridLength(layoutProgress * 1.32, GridUnitType.Star) : new GridLength(0);
        if (!statsWishMode) salaryArea.Opacity = layoutProgress * layoutProgress;
        int width = (int)Math.Round(layoutStartWidth + (layoutTargetWidth - layoutStartWidth) * eased);
        int x = (int)Math.Round(layoutStartX + (layoutTargetX - layoutStartX) * eased);
        layoutCurrentWidth = width; layoutCurrentX = x;
        if (x != native.Position.X)
        {
            layoutHostX = x;
            SetWindowPos(hwnd, IntPtr.Zero, x, native.Position.Y, 0, 0, 0x0015 /* SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE */);
        }
        double dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
        int renderWidth = Math.Max(1, width - layoutInsetWidth);
        int renderHeight = Math.Max(1, layoutTargetHeight - layoutInsetHeight);
        bool sizeChanged = surface.Width != renderWidth / dpi || surface.Height != renderHeight / dpi;
        surface.Width = renderWidth / dpi; surface.Height = renderHeight / dpi;
        card.Width = surface.Width; card.Height = surface.Height;
        UpdateCompositionClip();
        // Resolve XAML sizing (including the glass brush's size-dependent geometry)
        // before widening the native outline into the newly visible pixels.
        if (sizeChanged) surface.UpdateLayout();
        desktopSource.UpdateVisualBounds(x + layoutInsetX, native.Position.Y + layoutInsetY, renderWidth, renderHeight);
        bool covered = desktopSource.AtlasCovers(x + layoutInsetX, native.Position.Y + layoutInsetY, renderWidth, renderHeight);
        bool published = desktopSource.SynchronizeVisualFrame();
        // Keep the initial native outline through two render submissions, matching
        // scale preview's reveal guard; UpdateLayout alone has not presented XAML.
        if (layoutFrameCount == 2)
        {
            UpdateLayoutHostClip(x, layoutHostWidth);
            if (!layoutWaitingBackdrop) layoutTransitionClock.Restart();
        }
        layoutFrameCount++;
        if (GlassProfile.Enabled)
        {
            double interval = layoutLastFrameAt == 0 ? 0 : GlassProfile.Ms(layoutLastFrameAt);
            layoutLastFrameAt = GlassProfile.Timestamp();
            GlassProfile.Event($"layout-frame p={layoutProgress:F3} ui={GlassProfile.Ms(frameStarted):F2} int={interval:F2} w={width} h={renderHeight} target={layoutTargetWidth} covered={(covered ? 1 : 0)} published={(published ? 1 : 0)}");
        }
        // Keep the native region stable; the composed clip owns the animated edge.
        if (time >= 1) CompleteLayoutTransition();
    }

    void BeginLayoutHost()
    {
        EnsureRenderEraseMonitor();
        if (!layoutHostActive)
        {
            if (!desktopSource.TryGetHostRenderBounds(out int x, out int y, out int width, out int height))
                throw new InvalidOperationException("无法读取布局视口。");
            layoutInsetX = x - native.Position.X; layoutInsetY = y - native.Position.Y;
            layoutInsetWidth = native.Size.Width - width; layoutInsetHeight = native.Size.Height - height;
        }
        layoutHostActive = true;
        layoutCurrentX = layoutStartX; layoutCurrentWidth = layoutStartWidth;
        layoutHostX = layoutStartX;
        layoutHostWidth = Math.Max(layoutStartWidth, layoutTargetWidth);
        int unionLeft = Math.Min(layoutStartX, layoutTargetX);
        int unionWidth = Math.Max(layoutStartX + layoutStartWidth, layoutTargetX + layoutTargetWidth) - unionLeft;
        // Keep HWND X pinned at layoutStartX on frame 0 (zero 1-frame jump vs XAML!) and only grow width if needed.
        // At the right screen edge, UpdateLayoutTransition glides X leftward in lockstep via SWP_NOSIZE SetWindowPos.
        layoutClipLeft = int.MinValue; layoutClipWidth = -1;
        if (native.Size.Width != layoutHostWidth || native.Size.Height != layoutTargetHeight)
        {
            native.Resize(new SizeInt32(layoutHostWidth, layoutTargetHeight));
            ClearTransparentHostBackground();
        }
        surface.RenderTransform = null;
        // Pre-capture the full on-screen union rectangle (including leftward expansion at the right screen edge)
        // so frames 1..N never stutter waiting for uncaptured desktop pixels.
        desktopSource.BeginVisualDrag(unionLeft + layoutInsetX, native.Position.Y + layoutInsetY,
            Math.Max(1, unionWidth - layoutInsetWidth), Math.Max(1, layoutTargetHeight - layoutInsetHeight));
        layoutWaitingBackdrop = layoutTargetWidth > layoutStartWidth;
        // Keep the exposed spare area clipped to the card until XAML has presented the first animated frame.
        UpdateLayoutHostClip(layoutStartX, layoutStartWidth);
        if (GlassProfile.Enabled)
            GlassProfile.Event($"layout-host x={layoutHostX} w={layoutHostWidth} start={layoutStartX}:{layoutStartWidth} target={layoutTargetX}:{layoutTargetWidth} inset={layoutInsetX},{layoutInsetY}:{layoutInsetWidth},{layoutInsetHeight}");
        // WinUI installs its caption handler after activation; keep our spare-area hit test first.
        sessionMonitor?.Dispose();
        sessionMonitor = new WinUIEx.Messaging.WindowMessageMonitor(this);
        sessionMonitor.WindowMessageReceived += OnSessionChanged;
        sessionMonitor.WindowMessageReceived += OnLayoutHitTest;
        sessionMonitor.WindowMessageReceived += OnStartupMouseMessage;
        sessionMonitor.WindowMessageReceived += OnEraseBackground;
        sessionMonitor.WindowMessageReceived += OnActivityMessage;
        sessionMonitor.WindowMessageReceived += OnStealthHotkeyMessage;
        sessionMonitor.WindowMessageReceived += OnPetEnterKeyMessage;
    }

    void UpdateLayoutHostClip(int x, int width)
    {
        int left = x + layoutInsetX - layoutHostX;
        int renderWidth = Math.Max(1, width - layoutInsetWidth);
        if (left == layoutClipLeft && renderWidth == layoutClipWidth) return;
        int top = layoutInsetY;
        int renderHeight = Math.Max(1, layoutTargetHeight - layoutInsetHeight);
        int diameter = (int)Math.Round(72 * pixelScale);
        const int guard = 4;
        SetProp(hwnd, "OffWorkWidget.GlassDiameterPx", new IntPtr(diameter));
        SetProp(hwnd, "OffWorkWidget.GlassGuardPx", new IntPtr(guard));
        IntPtr region = CreateContentRegion(left, top, left + renderWidth, top + renderHeight, diameter, guard);
        if (region == IntPtr.Zero) return;
        if (SetWindowRgn(hwnd, region, false) == 0) DeleteObject(region);
        else
        {
            surfaceClipBounds = null;
            layoutClipLeft = left; layoutClipWidth = renderWidth;
            ClearTransparentHostBackground();
        }
    }

    void FinishLayoutHost()
    {
        if (!layoutHostActive) return;
        layoutWaitingBackdrop = false;
        // The whole maximum rectangle was initialized before animation; skip redundant MoveAndResize when already exact.
        if (native.Position.X != layoutTargetX || native.Size.Width != layoutTargetWidth || native.Size.Height != layoutTargetHeight)
            native.MoveAndResize(new RectInt32(layoutTargetX, native.Position.Y, layoutTargetWidth, layoutTargetHeight));
        desktopSource.EndVisualDrag();
        surface.RenderTransform = null;
        layoutHostActive = false;
        UpdateRenderViewport();
    }

    void CompleteLayoutTransition()
    {
        transitionCoordinator.Complete(WidgetHostTransitionKind.SalaryLayout);
        if (GlassProfile.Enabled)
            GlassProfile.Event($"layout-complete frames={layoutFrameCount} elapsed={layoutTransitionClock.Elapsed.TotalMilliseconds:F1} progress={layoutProgress:F3}");
        layoutTransitionActive = false; layoutTransitionClock.Stop(); CompositionTarget.Rendering -= AnimateLayoutTransition;
        if (!statsWishMode) salaryArea.Opacity = 1;
        FinishLayoutHost();
        Refresh();
        FitCaptionToColumn();
        FitCountdownToColumn();
    }

}
