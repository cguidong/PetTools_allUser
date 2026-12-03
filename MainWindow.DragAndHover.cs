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
        // Respect left-handed primary button swap (SM_SWAPBUTTON) instead of hardcoded physical VK_LBUTTON.
        internal static bool IsPrimaryMouseButtonDown()
            => (GetAsyncKeyState(GetSystemMetrics(23 /* SM_SWAPBUTTON */) != 0 ? 0x02 : VK_LBUTTON) & 0x8000) != 0;
    Win32Point previousTapCursor;
    PointInt32 doubleTapStartWindow;
    long previousTapAt = -10000;
    bool restoreDoubleTapPosition;
    long lastDoubleClickSettingsAt = -1000;

    bool routedMousePressSeen, watchingStartupPress;
    Win32Point startupPressCursor;
    Point startupPressPoint;

    void OnStartupMouseMessage(object? sender, WinUIEx.Messaging.WindowMessageEventArgs args)
    {
        if (routedMousePressSeen || disposed || exiting || startupMaskActive ||
            settings.MouseClickThrough || layoutHostActive || scalePreviewHostActive) return;
        if (args.Message.MessageId == 0x0202 /* WM_LBUTTONUP */ || args.Message.MessageId == 0x001F /* WM_CANCELMODE */)
        {
            StopWatchingStartupPress();
            return;
        }
        if (args.Message.MessageId != 0x0201 /* WM_LBUTTONDOWN */ || watchingStartupPress || isDragging) return;
        // Promoted pen/touch mouse messages belong exclusively to their XAML pointer.
        if ((GetMessageExtraInfo().ToInt64() & 0xffffff00L) == 0xff515700L) return;
        long client = args.Message.LParam.ToInt64();
        var press = new Win32Point { X = (short)client, Y = (short)(client >> 16) };
        var origin = new Win32Point();
        if (!ClientToScreen(args.Message.Hwnd, ref press) || !ClientToScreen(hwnd, ref origin)) return;
        double dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
        var point = new Point((press.X - origin.X) / dpi, (press.Y - origin.Y) / dpi);
        if (!IsPointInside(card, point) || IsPointInside(earningsEye, point) || IsPointInside(coinBankButton, point) ||
            (statsWishMode && IsPointInside(stats, point)) || (planetRenderer != null && (GetAsyncKeyState(0x12) & 0x8000) != 0)) return;
        startupPressCursor = press;
        startupPressPoint = point;
        watchingStartupPress = true;
        CompositionTarget.Rendering += OnStartupPressFrame;
    }

    void StopWatchingStartupPress()
    {
        if (!watchingStartupPress) return;
        watchingStartupPress = false;
        CompositionTarget.Rendering -= OnStartupPressFrame;
    }

    void OnStartupPressFrame(object? sender, object args)
    {
        if (!watchingStartupPress) return;
        if (disposed || exiting || settings.MouseClickThrough || layoutHostActive || scalePreviewHostActive ||
            isDragging || !IsWindowVisible(hwnd) || GetForegroundWindow() != hwnd || !IsPrimaryMouseButtonDown())
        {
            StopWatchingStartupPress();
            return;
        }
        if (!GetCursorPos(out var cursor) ||
            (Math.Abs((long)cursor.X - startupPressCursor.X) < GetSystemMetrics(68) &&
             Math.Abs((long)cursor.Y - startupPressCursor.Y) < GetSystemMetrics(69))) return;

        // WinUI can receive the native down before routing any XAML press. Only
        // recover a real drag; clicks and control gestures stay with their owners.
        StopWatchingStartupPress();
        HideHoverEffect();
        StopPetTransition();
        StopStealthTransition();
        dragStartedOnPet = IsPointInside(pet, startupPressPoint);
        if (BeginCardDrag(startupPressCursor, startupPressPoint, null))
        {
            GlassProfile.Event("startup-mouse-drag-recovered");
            UpdateDragFrame();
        }
    }

    void OnCardPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(surface);
        Win32Point? nativePressCursor = null;
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse && point.Properties.IsLeftButtonPressed)
        {
            if (watchingStartupPress) nativePressCursor = startupPressCursor;
            routedMousePressSeen = true;
            StopWatchingStartupPress();
            if (isDragging) { e.Handled = true; return; }
        }
        bool altDown = (GetAsyncKeyState(0x12) & 0x8000) != 0;
        if (planetRenderer != null && (point.Properties.IsMiddleButtonPressed || (point.Properties.IsLeftButtonPressed && altDown)))
        {
            if (card.CapturePointer(e.Pointer))
            {
                planetSpinDragging = true;
                planetSpinPointerId = e.Pointer.PointerId;
                planetSpinLastPoint = point.Position;
                planetRenderer.BeginUserSpin();
                e.Handled = true;
            }
            return;
        }
        if (!point.Properties.IsLeftButtonPressed) return;
        bool overStats = false;
        dragStartedOnPet = false;
        for (DependencyObject? source = e.OriginalSource as DependencyObject; source != null && source != card; source = VisualTreeHelper.GetParent(source))
        {
            if (source is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase) return;
            if (source is Image || ReferenceEquals(source, pet.Parent)) dragStartedOnPet = true;
            if (ReferenceEquals(source, stats)) overStats = true;
        }

        HideHoverEffect();
        StopPetTransition();
        StopStealthTransition();
        if (layoutTransitionActive) CompleteLayoutTransition();
        if (scalePreviewHostActive) { EndScalePreviewHost(); ApplyWidgetSize(); }

        if (overStats && statsWishMode)
        {
            if (statsDragSettling) { e.Handled = true; return; }
            if (card.CapturePointer(e.Pointer))
            {
                statsDragging = true;
                statsDragPointerId = e.Pointer.PointerId; statsDragStartY = point.Position.Y;
                BeginStatsDrag();
                e.Handled = true;
            }
            return;
        }

        // On startup, a delayed routed press must use the physical position of the original mouse-down.
        Win32Point pressCursor;
        if (nativePressCursor is { } originalPress) pressCursor = originalPress;
        else if (!GetCursorPos(out pressCursor)) return;

        if (BeginCardDrag(pressCursor, point.Position, e.Pointer)) e.Handled = true;
    }

    bool BeginCardDrag(Win32Point pressCursor, Point point, Pointer? pointer)
    {
        long tapAt = elapsed.ElapsedMilliseconds;
        bool sameTapSequence = pointer != null && tapAt - previousTapAt <= GetDoubleClickTime() &&
            Math.Abs(pressCursor.X - previousTapCursor.X) <= GetSystemMetrics(36) &&
            Math.Abs(pressCursor.Y - previousTapCursor.Y) <= GetSystemMetrics(37);
        if (!sameTapSequence) doubleTapStartWindow = native.Position;
        restoreDoubleTapPosition = sameTapSequence;
        if (sameTapSequence) CancelPendingKoi3DClick();
        previousTapCursor = pressCursor; previousTapAt = tapAt;

        dragUsesMouse = pointer == null || pointer.PointerDeviceType == PointerDeviceType.Mouse;
        dragReleasePending = false;
        isDragging = true;
        if (pointer != null && !card.CapturePointer(pointer)) { isDragging = false; dragUsesMouse = false; return false; }
        if (elapsed.ElapsedMilliseconds - lastPriorityCheckAt >= 60000)
        {
            lastPriorityCheckAt = elapsed.ElapsedMilliseconds;
            App.EnsureInteractiveProcessPriority();
        }
        StartDragReleaseMonitor();
        UpdateActivityRegistration();
        desktopSource.DragPending = true;
        desktopSource.WakeRendering();
        // Pre-warm the 384px drag prefetch atlas immediately on pointer-down (skipping pet taps & double-clicks)
        // so the very first pixel of drag movement glides on an already-uploaded wide atlas with zero initial freeze.
        if (!dragStartedOnPet && !sameTapSequence)
            desktopSource.PrepareWindowMove();
        // Attach fallback VSync drag driver whenever desktopSource is NOT actively rendering
        // (covers 100% opaque Koi3D, sleep/paused glass, or pre-Loaded startup drag).
        if (!desktopSource.IsRendering && !pausedDragRendering)
        {
            pausedDragRendering = true;
            CompositionTarget.Rendering += OnPausedDragRendering;
        }
        dragMoved = false;
        initialWindowPos = native.Position;
        dragWindowSize = native.Size;
        dragDpi = Math.Max(96u, GetDpiForWindow(hwnd));
        if (desktopSource.TryGetHostRenderBounds(out int initRx, out int initRy, out _, out _))
        {
            dragChildInsetX = initRx - initialWindowPos.X;
            dragChildInsetY = initRy - initialWindowPos.Y;
        }
        else
        {
            dragChildInsetX = dragChildInsetY = 0;
        }
        dragLastMonitor = IntPtr.Zero;
        dragVelX = dragVelY = 0;
        dragAnchorX = point.X / PhysicalScale;
        dragAnchorY = point.Y / PhysicalScale;
        lastDragVelSampleAt = elapsed.ElapsedMilliseconds;
        lastDragVelSampleSec = elapsed.Elapsed.TotalSeconds;
        lastDragPosition = initialWindowPos;
        initialCursor = pressCursor;
        return true;
    }

    void OnCardPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (isDragging)
        {
            // Large pointer deltas can arrive between composition frames. Cap input-driven
            // moves at 200 Hz, and let Rendering catch the last sample between notifications.
            if (!dragMoved || elapsed.Elapsed.TotalSeconds - lastDragVelSampleSec >= .005)
                UpdateDragFrame();
            e.Handled = true;
            return;
        }
        var point = e.GetCurrentPoint(surface).Position;
        glass.SetInteraction(2 * point.X / Math.Max(1, surface.Width) - 1, 2 * point.Y / Math.Max(1, surface.Height) - 1, true);
        if (!cardPointerInside) SetCardPointerInside(true);
        if (planetSpinDragging)
        {
            if (e.Pointer.PointerId == planetSpinPointerId)
            {
                double dx = (point.X - planetSpinLastPoint.X) / PhysicalScale;
                double dy = (point.Y - planetSpinLastPoint.Y) / PhysicalScale;
                planetSpinLastPoint = point;
                planetRenderer?.ApplyUserSpinDelta(dx, dy);
            }
            e.Handled = true;
            return;
        }
        if (statsDragging)
        {
            if (e.Pointer.PointerId == statsDragPointerId) UpdateStatsDrag(point.Y);
            e.Handled = true;
            return;
        }
    }

    void StartDragReleaseMonitor()
    {
        if (dragReleaseTimer == null)
        {
            dragReleaseTimer = DispatcherQueue.CreateTimer();
            dragReleaseTimer.Tick += (_, __) => CheckDragRelease();
        }
        // Only a release watchdog. HWND motion and atlas sampling share Rendering.
        dragReleaseTimer.Interval = TimeSpan.FromMilliseconds(50);
        dragReleaseTimer.Start();
    }

    bool CheckDragRelease()
    {
        if (!isDragging || disposed || dragReleasePending) return true;
        // Pointer events can be lost while the HWND moves under the cursor.
        if (dragUsesMouse && !IsPrimaryMouseButtonDown())
        {
            dragReleasePending = true;
            GlassProfile.Event("drag-auto-release");
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!dragReleasePending) return;
                dragReleasePending = false;
                if (isDragging && TryGetHoverPoint(out Point point)) FinishCardPress(null, point);
                else if (isDragging) EndDrag(null, sampleFinalPosition: true);
            });
            return true;
        }
        return false;
    }

    void StopPausedDragRendering()
    {
        if (!pausedDragRendering) return;
        pausedDragRendering = false;
        CompositionTarget.Rendering -= OnPausedDragRendering;
    }

    void OnPausedDragRendering(object? sender, object args)
    {
        if (!isDragging || disposed) { StopPausedDragRendering(); return; }
        UpdateDragFrame();
    }

    void UpdateDragFrame()
    {
        if (CheckDragRelease()) return;
        if (!GetCursorPos(out Win32Point currentCursor)) return;
        int dx = currentCursor.X - initialCursor.X, dy = currentCursor.Y - initialCursor.Y;
        if (!dragMoved)
        {
            if (cachedDragThresholdX <= 0)
            {
                cachedDragThresholdX = Math.Max(1, GetSystemMetrics(68));
                cachedDragThresholdY = Math.Max(1, GetSystemMetrics(69));
            }
            if (Math.Abs(dx) < cachedDragThresholdX && Math.Abs(dy) < cachedDragThresholdY) return;
        }
        var target = new PointInt32(initialWindowPos.X + dx, initialWindowPos.Y + dy);
        if (target.X == lastDragPosition.X && target.Y == lastDragPosition.Y)
        {
            if (dragMoved && elapsed.ElapsedMilliseconds - lastDragVelSampleAt > 75)
                glass.SetDragVelocity(0, 0);
            return;
        }
        var position = ClampDragPosition(target);
        if (position.X == lastDragPosition.X && position.Y == lastDragPosition.Y)
        {
            if (dragMoved && elapsed.ElapsedMilliseconds - lastDragVelSampleAt > 75)
                glass.SetDragVelocity(0, 0);
            return;
        }
        // Keep the HWND at normal size. Pure motion reuses one uploaded scene
        // instead of cropping and uploading the card bitmap at each position.
        bool firstMove = !dragMoved;
        long moveStarted = GlassProfile.Timestamp();
        SetWindowPos(hwnd, IntPtr.Zero, position.X, position.Y, 0, 0, 0x0015 /* SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE */);
        desktopSource.NotifyHostDragPosition(position.X + dragChildInsetX, position.Y + dragChildInsetY);
        if (GlassProfile.Enabled)
        {
            double moveMs = GlassProfile.Ms(moveStarted);
            if (moveMs >= 4) GlassProfile.Event($"drag-move {moveMs:F1}ms");
        }
        long velNow = elapsed.ElapsedMilliseconds;
        double velNowSec = elapsed.Elapsed.TotalSeconds;
        double velScale = dragDpi / 96.0 * PhysicalScale;
        (dragVelX, dragVelY) = WidgetDragPhysics.SmoothVelocity(
            dragVelX, dragVelY,
            position.X - lastDragPosition.X, position.Y - lastDragPosition.Y,
            velScale, Math.Max(0.002, velNowSec - lastDragVelSampleSec));
        glass.SetDragVelocity(dragVelX, dragVelY);
        lastDragVelSampleAt = velNow;
        lastDragVelSampleSec = velNowSec;
        lastDragPosition = position;
        dragMoved = true;
        restoreDoubleTapPosition = false;
        if (firstMove)
        {
            SetPetAnimationsDragPaused(true);
            PauseAmbientStoriesForDrag(true);
            desktopSource.BeginWindowMove();
            if (desktopSource.TryGetHostRenderBounds(out int rx, out int ry, out _, out _))
            {
                dragChildInsetX = rx - position.X;
                dragChildInsetY = ry - position.Y;
            }
            else
            {
                dragChildInsetX = dragChildInsetY = 0;
            }
        }
    }

    void SetPetAnimationsDragPaused(bool paused)
    {
        if (petAnimation != null) petAnimation.DragPaused = paused;
        if (napAnimation != null) napAnimation.DragPaused = paused;
        if (slackAnimation != null) slackAnimation.DragPaused = paused;
        if (startWorkAnimation != null) startWorkAnimation.DragPaused = paused;
        if (coinPetAnimation != null) coinPetAnimation.DragPaused = paused;
        if (reminderAnimation != null) reminderAnimation.DragPaused = paused;
    }

    SizeInt32 dragWindowSize;
    uint dragDpi = 96;
    IntPtr dragLastMonitor;
    NativeClientRect dragLastMonitorBounds;
    int dragSnappedEdgeX, dragSnappedEdgeY;
    int dragChildInsetX, dragChildInsetY;
    int cachedDragThresholdX, cachedDragThresholdY;
    long lastAltKeyCheckMs;
    bool cachedAltHeld;

    PointInt32 ClampDragPosition(PointInt32 position)
    {
        var size = dragWindowSize.Width > 0 ? dragWindowSize : native.Size;
        var center = new Win32Point { X = position.X + size.Width / 2, Y = position.Y + size.Height / 2 };
        int left, top, right, bottom;
        IntPtr mon = MonitorFromPoint(center, 2 /* MONITOR_DEFAULTTONEAREST */);
        if (mon != IntPtr.Zero && mon == dragLastMonitor)
        {
            left = dragLastMonitorBounds.Left; top = dragLastMonitorBounds.Top;
            right = dragLastMonitorBounds.Right; bottom = dragLastMonitorBounds.Bottom;
        }
        else if (TryGetMonitorBounds(center, out var bounds))
        {
            dragLastMonitor = mon;
            dragLastMonitorBounds = bounds;
            uint newDpi = Math.Max(96u, GetDpiForWindow(hwnd));
            if (newDpi != dragDpi)
            {
                dragDpi = newDpi;
                dragWindowSize = native.Size;
                if (desktopSource.TryGetHostRenderBounds(out int curRx, out int curRy, out _, out _))
                {
                    var curPos = native.Position;
                    dragChildInsetX = curRx - curPos.X;
                    dragChildInsetY = curRy - curPos.Y;
                }
            }
            dragSnappedEdgeX = 0; dragSnappedEdgeY = 0;
            left = bounds.Left; top = bounds.Top; right = bounds.Right; bottom = bounds.Bottom;
        }
        else
        {
            var area = DisplayArea.GetFromPoint(new PointInt32(center.X, center.Y), DisplayAreaFallback.Nearest).OuterBounds;
            left = area.X; top = area.Y; right = area.X + area.Width; bottom = area.Y + area.Height;
        }
        // Keep the entire glass source on a real display, including the taskbar area.
        var (cx, cy) = WidgetDragPhysics.ClampToBounds(position.X, position.Y, size.Width, size.Height, left, top, right, bottom);
        long altNow = elapsed.ElapsedMilliseconds;
        if (altNow - lastAltKeyCheckMs >= 32)
        {
            lastAltKeyCheckMs = altNow;
            cachedAltHeld = (GetAsyncKeyState(0x12) & 0x8000) != 0;
        }
        bool altHeld = cachedAltHeld;
        if (!altHeld)
        {
            int snapPx = Math.Max(6, (int)Math.Round(8.0 * dragDpi / 96.0));
            double dragSpeedDip = Math.Sqrt(dragVelX * dragVelX + dragVelY * dragVelY);
            (cx, cy) = WidgetDragPhysics.SnapToEdgesWithHysteresis(
                cx, cy, size.Width, size.Height, left, top, right, bottom, snapPx, dragSpeedDip,
                ref dragSnappedEdgeX, ref dragSnappedEdgeY);
        }
        else { dragSnappedEdgeX = 0; dragSnappedEdgeY = 0; }
        return new PointInt32(cx, cy);
    }

    bool TryGetMonitorBounds(Win32Point point, out NativeClientRect bounds)
    {
        IntPtr monitor = MonitorFromPoint(point, 2 /* MONITOR_DEFAULTTONEAREST */);
        var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
        if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
        {
            bounds = info.MonitorRect;
            return true;
        }
        bounds = default;
        return false;
    }

    void EnsureRenderEraseMonitor()
    {
        IntPtr render = FindWindowEx(hwnd, IntPtr.Zero, "Microsoft.UI.Content.DesktopChildSiteBridge", null);
        if (render == IntPtr.Zero || render == eraseRenderHandle) return;
        renderEraseMonitor?.Dispose();
        eraseRenderHandle = render;
        renderEraseMonitor = new WinUIEx.Messaging.WindowMessageMonitor(render);
        renderEraseMonitor.WindowMessageReceived += OnEraseBackground;
        renderEraseMonitor.WindowMessageReceived += OnStartupMouseMessage;
        renderEraseMonitor.WindowMessageReceived += OnLayoutHitTest;
        renderEraseMonitor.WindowMessageReceived += OnPetEnterKeyMessage;
    }

    bool viewportUpdatePending;
    double lastDragVelSampleSec;
    double hoverEffectStartMs, hoverEffectReadyMs;
    void OnEraseBackground(object? sender, WinUIEx.Messaging.WindowMessageEventArgs args)
    {
        if (disposed) return;
        if (args.Message.Hwnd == eraseRenderHandle && args.Message.MessageId == 0x0005 /* WM_SIZE */)
        {
            // The XAML child can resize after AppWindow. Clear its final backing (BLACK_BRUSH = transparent),
            // then align the glass shape and native region to that actual viewport.
            args.Result = DefSubclassProc(args.Message.Hwnd, args.Message.MessageId, args.Message.WParam, args.Message.LParam);
            args.Handled = true;
            ClearTransparentHostBackground();
            if (!viewportUpdatePending)
            {
                viewportUpdatePending = true;
                DispatcherQueue.TryEnqueue(DispatcherQueuePriority.High, () =>
                {
                    viewportUpdatePending = false;
                    if (!disposed && !exiting) UpdateRenderViewport();
                });
            }
            return;
        }
        if (args.Message.MessageId != 0x0014 /* WM_ERASEBKGND */) return;
        IntPtr dc = (IntPtr)args.Message.WParam;
        if (dc == IntPtr.Zero || !GetClientRect(args.Message.Hwnd, out NativeClientRect bounds)) return;
        // Paint before the default procedure can expose white during a cold resize.
        // Black is the zero-alpha backing used by TransparentTintBackdrop.
        if (FillRect(dc, ref bounds, GetStockObject(4 /* BLACK_BRUSH */)) == 0) return;
        args.Result = (IntPtr)1;
        args.Handled = true;
    }

    bool ClearTransparentHostBackground()
    {
        EnsureRenderEraseMonitor();
        bool cleared = ClearTransparentWindowBackground(hwnd);
        if (eraseRenderHandle != IntPtr.Zero)
            cleared = ClearTransparentWindowBackground(eraseRenderHandle) && cleared;
        return cleared;
    }

    static bool ClearTransparentWindowBackground(IntPtr window)
    {
        if (!GetClientRect(window, out NativeClientRect bounds)) return false;
        IntPtr dc = GetDC(window);
        if (dc == IntPtr.Zero) return false;
        try { return FillRect(dc, ref bounds, GetStockObject(4 /* BLACK_BRUSH */)) != 0; }
        finally { ReleaseDC(window, dc); }
    }

    void OnCardPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (planetSpinDragging)
        {
            planetSpinDragging = false;
            planetRenderer?.EndUserSpin();
            try { card.ReleasePointerCapture(e.Pointer); } catch { }
            e.Handled = true;
            return;
        }
        if (statsDragging)
        {
            double clickY = e.GetCurrentPoint(stats).Position.Y;
            int clickDirection = clickY < stats.ActualHeight / 2 ? 1 : -1;
            EndStatsDragRelease(e.Pointer, allowClick: true, clickDirection);
            e.Handled = true;
            return;
        }
        FinishCardPress(e.Pointer, e.GetCurrentPoint(surface).Position);
        e.Handled = true;
    }

    void FinishCardPress(Pointer? pointer, Point point)
    {
        bool clicked = isDragging && !dragMoved && GetCursorPos(out Win32Point cursor) &&
            Math.Abs(cursor.X - initialCursor.X) < GetSystemMetrics(68) &&
            Math.Abs(cursor.Y - initialCursor.Y) < GetSystemMetrics(69);
        int activeEffect = shopEffectPreview ?? ambientEffectKind;
        if (clicked && !dragStartedOnPet && activeEffect == Koi3DShopEffect)
        {
            if (restoreDoubleTapPosition) CancelPendingKoi3DClick();
            else ScheduleKoi3DClick(point.X / PhysicalScale, point.Y / PhysicalScale);
        }
        else if (clicked && !dragStartedOnPet && activeEffect == 17)
        {
            ambientClick = new Point(point.X / PhysicalScale, point.Y / PhysicalScale);
            nextAmbientEffectAt = elapsed.ElapsedMilliseconds;
        }
        else if (clicked && !dragStartedOnPet && (activeEffect == 25 || activeEffect == 26))
        {
            planetRenderer?.KickSpin(3.6f, 0.25f);
        }
        bool clickedPet = clicked && (dragStartedOnPet || IsPointInside(pet, point));
        bool triggerDoubleClickSettings = clicked && restoreDoubleTapPosition && !dragStartedOnPet && !clickedPet;
        if (triggerDoubleClickSettings && settings.WishEnabled && IsPointInside(stats, point))
            triggerDoubleClickSettings = false;
        if (triggerDoubleClickSettings && IsPointInside(coinBankButton, point))
            triggerDoubleClickSettings = false;
        EndDrag(pointer, sampleFinalPosition: true);
        if (triggerDoubleClickSettings)
        {
            restoreDoubleTapPosition = false;
            if (native.Position.X != doubleTapStartWindow.X || native.Position.Y != doubleTapStartWindow.Y)
            {
                native.Move(doubleTapStartWindow);
                settings.X = doubleTapStartWindow.X; settings.Y = doubleTapStartWindow.Y;
                Save(); desktopSource.Capture();
            }
            lastDoubleClickSettingsAt = elapsed.ElapsedMilliseconds;
            OpenSettings();
            return;
        }
        if (clickedPet) EarnFromWidgetClick(point);
    }

    void OnCardPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (planetSpinDragging)
        {
            planetSpinDragging = false;
            planetRenderer?.EndUserSpin();
            return;
        }
        if (statsDragging)
        {
            statsDragOffset = 0; statsDragMoved = false;
            EndStatsDragRelease(e.Pointer, allowClick: false);
            return;
        }
        // During ultra-fast drags, WinUI 3 can drop XAML pointer capture transiently while
        // the primary mouse button is still physically held down. Keep dragging seamlessly via
        // GetCursorPos in UpdateDragFrame() and let CheckDragRelease() end on actual button-up.
        // Reacquiring capture from inside this notification can reenter WinUI's input dispatch.
        if (isDragging && dragUsesMouse && IsPrimaryMouseButtonDown())
        {
            GlassProfile.Event("drag-capture-lost-while-down");
            return;
        }
        EndDrag(e.Pointer);
    }

    void EndDrag(Pointer? pointer, bool sampleFinalPosition = false)
    {
        if (planetSpinDragging) { planetSpinDragging = false; planetRenderer?.EndUserSpin(); }
        if (!isDragging || endingDrag) return;
        endingDrag = true;
        isDragging = false;
        bool actuallyMoved = dragMoved;
        try
        {
            // Only a normal release can add the final unsampled movement.
            // Cancellation/activation loss keeps the last position already shown.
            if (sampleFinalPosition && GetCursorPos(out Win32Point cursor))
            {
                int dx = cursor.X - initialCursor.X, dy = cursor.Y - initialCursor.Y;
                if (dragMoved || Math.Abs(dx) >= GetSystemMetrics(68) || Math.Abs(dy) >= GetSystemMetrics(69))
                {
                    lastDragPosition = ClampDragPosition(new PointInt32(initialWindowPos.X + dx, initialWindowPos.Y + dy));
                    if (native.Position.X != lastDragPosition.X || native.Position.Y != lastDragPosition.Y)
                    {
                        native.Move(lastDragPosition);
                        actuallyMoved = true;
                    }
                }
            }
            // Pure clicks (e.g. feeding koi, tapping pet, spinning planet) never moved the HWND:
            // skip synchronous settings.xml Save(), HWND_TOPMOST flush, and backdrop recapture to eliminate click hitches.
            if (actuallyMoved)
            {
                EnsureWidgetOnScreen();
                if (settings.Topmost)
                    SetWindowPos(hwnd, new IntPtr(-1) /* HWND_TOPMOST */, 0, 0, 0, 0, 0x0013 /* SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE */);
                settings.X = native.Position.X; settings.Y = native.Position.Y;
                RecordCurrentTopologyPosition(settings.X, settings.Y);
                Save(); desktopSource.Capture();
            }
        }
        catch (Exception ex) { Debug.WriteLine(ex.Message); }
        finally
        {
            desktopSource.DragPending = false;
            glass.SetDragVelocity(0, 0);

            try { desktopSource.EndWindowMove(); } catch (Exception ex) { Debug.WriteLine(ex.Message); }
            try { card.ReleasePointerCaptures(); } catch (Exception ex) { Debug.WriteLine(ex.Message); }
            SetPetAnimationsDragPaused(settingsWindowDragging || windowSleepPaused || minimalIdleActive);
            PauseAmbientStoriesForDrag(settingsWindowDragging || windowSleepPaused || minimalIdleActive);
            dragSnappedEdgeX = 0; dragSnappedEdgeY = 0;
            StopPausedDragRendering();
            dragReleaseTimer?.Stop();
            dragMoved = false;
            dragUsesMouse = false;
            dragReleasePending = false;
            dragStartedOnPet = false;
            endingDrag = false;
            UpdateActivityRegistration();
            if (actuallyMoved)
            {
                lastRequestedThemeSwitchAt = -10000;
                if (!disposed && !exiting)
                {
                    DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
                    {
                        if (!disposed && !exiting && !isDragging) { UpdateAppearance(); Refresh(); }
                    });
                }
            }
            if (hoverDragArmed && settings.MouseClickThrough)
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (isDragging) return;
                    DisarmHoverDrag();
                    // Disarming resets the dwell timer so hovering can start again in place.
                });
        }
    }

    bool TryTriggerPetEnterCoin()
    {
        if (disposed || exiting || EffectiveStealthMode || EffectivePetId == "none") return false;
        if (!TryGetHoverPoint(out Point pt) || !IsPointInside(pet, pt)) return false;
        EarnFromWidgetClick(pt);
        return true;
    }

    void OnSurfaceKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter && TryTriggerPetEnterCoin())
            e.Handled = true;
    }

    void OnPetEnterKeyMessage(object? sender, WinUIEx.Messaging.WindowMessageEventArgs args)
    {
        if (args.Message.MessageId == 0x0100 /* WM_KEYDOWN */ && (int)args.Message.WParam == 0x0D /* VK_RETURN */)
        {
            if (TryTriggerPetEnterCoin())
            {
                args.Result = IntPtr.Zero;
                args.Handled = true;
            }
        }
    }

    void OnSurfacePointerReleased(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(surface);
        if (point.Properties.PointerUpdateKind != PointerUpdateKind.RightButtonReleased) return;
        if (e.Pointer.PointerDeviceType != PointerDeviceType.Mouse) return;
        ShowContextMenu(point.Position, mouse: true);
        e.Handled = true;
    }

    void OnSurfaceRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        // Card releases are handled before they bubble, so RightTapped remains
        // the reliable mouse entry, and it also covers touch long-press.
        if (e.PointerDeviceType == PointerDeviceType.Mouse &&
            Environment.TickCount64 - widgetMenuShownAt < 600) { e.Handled = true; return; }
        ShowContextMenu(e.GetPosition(surface), e.PointerDeviceType == PointerDeviceType.Mouse);
        e.Handled = true;
    }

    void ShowContextMenu(Point point, bool mouse)
    {
        if (disposed) return;
        if (widgetMenuOpen)
        {
            try { widgetMenu?.Hide(); } catch { }
            widgetMenuOpen = false;
        }
        if (isDragging) EndDrag(null, sampleFinalPosition: true);
        int screenX, screenY;
        if (mouse)
        {
            if (!GetCursorPos(out Win32Point cursor)) return;
            screenX = cursor.X; screenY = cursor.Y;
        }
        else if (!TrySurfacePointToScreen(point, out screenX, out screenY)) return;
        WidgetMenuWindow menu;
        try { menu = EnsureWidgetMenu(); }
        catch (Exception ex) { Debug.WriteLine("右键菜单无法创建：" + ex.Message); return; }
        widgetMenuShownAt = Environment.TickCount64;
        GlassProfile.Event("context-menu-show");
        widgetMenuOpen = true;
        try
        {
            menu.SetClickThrough(settings.MouseClickThrough);
            menu.SetStealthClockMode(EffectiveStealthMode);
            menu.SetIdleTextDim(settings.IdleTextDimEnabled);
            menu.ShowAt(screenX, screenY, SystemTheme.IsDark(), Math.Clamp(EffectiveScale, .85, 1.25));
        }
        catch (Exception ex)
        {
            widgetMenuOpen = false;
            Debug.WriteLine("右键菜单无法显示：" + ex.Message);
        }
    }

    bool TrySurfacePointToScreen(Point point, out int x, out int y)
    {
        x = y = 0;
        var origin = new Win32Point();
        if (!ClientToScreen(hwnd, ref origin)) return false;
        double dpi = Math.Max(96, GetDpiForWindow(hwnd)) / 96.0;
        var local = surface.TransformToVisual(hostSurface).TransformPoint(point);
        x = origin.X + (int)Math.Round(local.X * dpi);
        y = origin.Y + (int)Math.Round(local.Y * dpi);
        return true;
    }

    void ApplyMouseClickThrough()
    {
        if (!settings.MouseClickThrough) HideHoverEffect();
        bool clickThrough = settings.MouseClickThrough && !hoverDragArmed;
        if (clickThrough)
        {
            EndDrag(null);
            glass.SetInteraction(0, 0, false);
        }
        int extended = GetWindowLong(hwnd, GWL_EXSTYLE);
        int next = clickThrough
            ? extended | WS_EX_LAYERED | WS_EX_TRANSPARENT
            : extended & ~(WS_EX_LAYERED | WS_EX_TRANSPARENT);
        if (startupMaskActive) next |= WS_EX_LAYERED;
        if (next == extended) return;
        SetWindowLong(hwnd, GWL_EXSTYLE, next);
        // Keep XAML opaque at the window level; only mouse input passes through.
        if (clickThrough || startupMaskActive) SetLayeredWindowAttributes(hwnd, 0, startupMaskActive ? (byte)0 : (byte)255, 2 /* LWA_ALPHA */);
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x0037 /* FRAMECHANGED | NOACTIVATE | NOZORDER | NOMOVE | NOSIZE */);
        if (!startupMaskActive) desktopSource?.ReapplyCaptureAffinity(forceCycle: true);
    }

    int HoverDragDelaySeconds => Math.Clamp(settings.HoverDragSeconds, 1, 3);

    void ResetHoverHold()
    {
        hoverHoldSinceTick = 0;
        hoverHoldX = hoverHoldY = hoverSampleX = hoverSampleY = 0;
    }

    void UpdateHoverDragMonitor()
    {
        UpdatePetHoverMonitor();
        bool active = !exiting && !disposed && settings.MouseClickThrough && !startupMaskActive && startupRevealStarted && IsWindowVisible(hwnd);
        if (hoverMonitorActive != active)
        {
            hoverMonitorActive = active;
            GlassProfile.Event(active ? "hover-monitor-start" : "hover-monitor-stop");
        }
        if (!active)
        {
            hoverDragTimer?.Stop();
            hoverDragSinceTick = 0;
            ResetHoverHold();
            HideHoverEffect();
            if (hoverDragArmed) DisarmHoverDrag(false);
            if (cardPointerInside && !IsCursorOverWidget()) SetCardPointerInside(false);
            return;
        }
        if (hoverDragTimer == null)
        {
            hoverDragTimer = DispatcherQueue.CreateTimer();
            hoverDragTimer.Interval = TimeSpan.FromMilliseconds(33);
            hoverDragTimer.Tick += (_, __) => OnHoverDragTick();
        }
        hoverDragTimer.Start();
    }

    bool IsCursorOverWidget()
    {
        if (!GetCursorPos(out Win32Point cursor) || !GetClientRect(hwnd, out NativeClientRect client)) return false;
        var origin = new Win32Point();
        if (!ClientToScreen(hwnd, ref origin)) return false;
        const int inset = 2;
        if (cursor.X < origin.X + inset || cursor.X >= origin.X + client.Right - inset ||
            cursor.Y < origin.Y + inset || cursor.Y >= origin.Y + client.Bottom - inset) return false;
        // WindowFromPoint skips this click-through widget. If the window it does
        // return is above us, the widget is visually covered and must not take input.
        IntPtr under = WindowFromPoint(cursor);
        if (under != IntPtr.Zero)
        {
            IntPtr cover = GetAncestor(under, GA_ROOT);
            if (cover == IntPtr.Zero) cover = under;
            if (cover != hwnd && trackingCoins)
            {
                GetWindowThreadProcessId(cover, out uint ownerProcess);
                var name = new System.Text.StringBuilder(128);
                GetClassName(cover, name, name.Capacity);
                if (ownerProcess == (uint)Environment.ProcessId && name.ToString().Contains("PopupWindowSiteBridge", StringComparison.Ordinal)) return true;
            }
            if (cover != hwnd)
            {
                int zGuard = 0;
                for (IntPtr window = GetTopWindow(IntPtr.Zero); window != IntPtr.Zero && zGuard++ < 256; window = GetWindow(window, GW_HWNDNEXT))
                {
                    if (window == hwnd) break;
                    if (window == cover) return false;
                }
            }
        }
        return true;
    }

    void OnHoverDragTick()
    {
        if (exiting || disposed || !settings.MouseClickThrough || startupMaskActive || !IsWindowVisible(hwnd))
        {
            UpdateHoverDragMonitor();
            return;
        }
        if (isDragging) return;
        bool inside = IsCursorOverWidget();
        if (cardPointerInside != inside) SetCardPointerInside(inside);
        if (!inside)
        {
            hoverDragSinceTick = 0;
            ResetHoverHold();
            HideHoverEffect();
            if (hoverDragArmed && !isDragging) DisarmHoverDrag();
            return;
        }
        if (hoverDragArmed)
        {
            if (uiSettings.AnimationsEnabled)
            {
                if (!hoverEffectVisible)
                    ShowHoverEffect(HoverEffects.Normalize(settings.HoverEffect), Environment.TickCount64 - HoverDragDelaySeconds * 1000L);
                SetHoverEffectReady();
            }
            return;
        }
        long now = Environment.TickCount64;
        if (!GetCursorPos(out Win32Point cursor))
        {
            hoverDragSinceTick = 0;
            ResetHoverHold();
            HideHoverEffect();
            return;
        }
        bool moved = hoverHoldSinceTick != 0 &&
            ((cursor.X - hoverSampleX) * (cursor.X - hoverSampleX) + (cursor.Y - hoverSampleY) * (cursor.Y - hoverSampleY) > HoverMoveSamplePx * HoverMoveSamplePx ||
             (cursor.X - hoverHoldX) * (cursor.X - hoverHoldX) + (cursor.Y - hoverHoldY) * (cursor.Y - hoverHoldY) > HoverHoldDriftPx * HoverHoldDriftPx);
        if (hoverHoldSinceTick == 0 || moved)
        {
            bool wasCounting = hoverDragSinceTick != 0;
            hoverHoldSinceTick = now;
            hoverHoldX = hoverSampleX = cursor.X;
            hoverHoldY = hoverSampleY = cursor.Y;
            hoverDragSinceTick = 0;
            HideHoverEffect();
            GlassProfile.Event(moved ? "hover-hold-reset" : "hover-hold-start");
            if (wasCounting) GlassProfile.Event("hover-drag-count-cancel");
            return;
        }
        hoverSampleX = cursor.X;
        hoverSampleY = cursor.Y;
        if (now - hoverHoldSinceTick < HoverHoldDelayMs)
        {
            hoverDragSinceTick = 0;
            HideHoverEffect();
            return;
        }
        if (hoverDragSinceTick == 0)
        {
            hoverDragSinceTick = now;
            GlassProfile.Event("hover-drag-count-start");
        }
        EnsureHoverEffect(hoverDragSinceTick);
        if (now - hoverDragSinceTick >= HoverDragDelaySeconds * 1000L) ArmHoverDrag();
    }

    void ArmHoverDrag()
    {
        if (hoverDragArmed || !settings.MouseClickThrough || exiting || disposed) return;
        hoverDragArmed = true;
        hoverDragSinceTick = 0;
        ResetHoverHold();
        // Drop only the input mask; the click-through setting stays enabled, so
        // the next leave/drag-end can hand mouse input back to the desktop.
        ApplyMouseClickThrough();
        if (uiSettings.AnimationsEnabled)
        {
            if (!hoverEffectVisible)
                ShowHoverEffect(HoverEffects.Normalize(settings.HoverEffect), Environment.TickCount64 - HoverDragDelaySeconds * 1000L);
            SetHoverEffectReady();
        }
        GlassProfile.Event("hover-drag-armed");
    }

    void DisarmHoverDrag(bool applyStyle = true)
    {
        if (!hoverDragArmed) return;
        hoverDragArmed = false;
        hoverDragSinceTick = 0;
        ResetHoverHold();
        HideHoverEffect();
        GlassProfile.Event("hover-drag-disarmed");
        if (applyStyle && settings.MouseClickThrough && !startupMaskActive && !exiting && !disposed)
            ApplyMouseClickThrough();
    }

    void HideWidget()
    {
        Diag("hide");
        CancelPolarCoinAction(true);
        hoverDragArmed = false;
        hoverDragSinceTick = 0;
        ResetHoverHold();
        HideHoverEffect();
        hoverDragTimer?.Stop();
        native.Hide();
        desktopSource.Pause();
        timer.Interval = TimeSpan.FromSeconds(1);
    }

    void BuildHoverEffect()
    {
        hoverEffectRoot.RenderTransform = hoverEffectTransform;
        hoverEffectTransform.ScaleX = hoverEffectTransform.ScaleY = (float)PhysicalScale;
        hoverEffectHalo.Center = new Point(.5, .5);
        hoverEffectHalo.GradientOrigin = new Point(.5, .5);
        hoverEffectHalo.RadiusX = hoverEffectHalo.RadiusY = .5;
        foreach (double offset in new[] { 0d, .35, .62, .84, 1d })
            hoverEffectHalo.GradientStops.Add(new GradientStop { Offset = offset });

        var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        hoverHaloVisual = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 92, Height = 92, Fill = hoverEffectHalo, Opacity = 0, IsHitTestVisible = false, RenderTransformOrigin = new Point(.5, .5), RenderTransform = hoverHaloScale };
        Canvas.SetLeft(hoverHaloVisual, 14); Canvas.SetTop(hoverHaloVisual, 14);
        hoverEffectRoot.Children.Add(hoverHaloVisual);

        hoverReadyRingOuter = new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = 56, Height = 56, Stroke = hoverEffectCompanion, StrokeThickness = 4.5,
            Fill = transparent, Opacity = 0, IsHitTestVisible = false,
            RenderTransformOrigin = new Point(.5, .5), RenderTransform = hoverReadyOuterScale
        };
        Canvas.SetLeft(hoverReadyRingOuter, 32); Canvas.SetTop(hoverReadyRingOuter, 32);
        hoverEffectRoot.Children.Add(hoverReadyRingOuter);

        hoverReadyRing = new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = 42, Height = 42, Stroke = hoverEffectAccent, StrokeThickness = 1.3,
            Fill = transparent, Opacity = 0, IsHitTestVisible = false,
            RenderTransformOrigin = new Point(.5, .5), RenderTransform = hoverReadyScale
        };
        Canvas.SetLeft(hoverReadyRing, 39); Canvas.SetTop(hoverReadyRing, 39);
        hoverEffectRoot.Children.Add(hoverReadyRing);

        hoverRipple1Scale = new ScaleTransform();
        hoverRipple1 = new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = 52, Height = 52, Stroke = hoverEffectCompanion, StrokeThickness = 3.4,
            Fill = transparent, Opacity = 0, IsHitTestVisible = false,
            RenderTransformOrigin = new Point(.5, .5), RenderTransform = hoverRipple1Scale
        };
        Canvas.SetLeft(hoverRipple1, 34); Canvas.SetTop(hoverRipple1, 34);
        hoverEffectRoot.Children.Add(hoverRipple1);

        hoverRipple2Scale = new ScaleTransform();
        hoverRipple2 = new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = 52, Height = 52, Stroke = hoverEffectAccent, StrokeThickness = 1.1,
            Fill = transparent, Opacity = 0, IsHitTestVisible = false,
            RenderTransformOrigin = new Point(.5, .5), RenderTransform = hoverRipple2Scale
        };
        Canvas.SetLeft(hoverRipple2, 34); Canvas.SetTop(hoverRipple2, 34);
        hoverEffectRoot.Children.Add(hoverRipple2);

        hoverOrbitTrack = new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = 46, Height = 46, Stroke = hoverOrbitRingBrush, StrokeThickness = 1,
            Fill = transparent, Opacity = 0, IsHitTestVisible = false
        };
        Canvas.SetLeft(hoverOrbitTrack, 37); Canvas.SetTop(hoverOrbitTrack, 37);
        hoverEffectRoot.Children.Add(hoverOrbitTrack);

        hoverOrbitProgress = CreateOrbitArc(20, hoverOrbitInk, 2.4, out hoverOrbitProgressFigure, out hoverOrbitProgressSegment);
        hoverEffectRoot.Children.Add(hoverOrbitProgress);

        hoverOrbitTrailSoft = CreateOrbitTrail(out hoverOrbitTrailSoftFigure, out hoverOrbitTrailSoftSegment);
        hoverEffectRoot.Children.Add(hoverOrbitTrailSoft);

        hoverOrbitTrail = CreateOrbitTrail(out hoverOrbitTrailFigure, out hoverOrbitTrailSegment);
        hoverEffectRoot.Children.Add(hoverOrbitTrail);

        hoverOrbitGlowBrush.Center = new Point(.5, .5);
        hoverOrbitGlowBrush.GradientOrigin = new Point(.5, .5);
        hoverOrbitGlowBrush.RadiusX = hoverOrbitGlowBrush.RadiusY = .5;
        hoverOrbitGlowBrush.GradientStops.Add(new GradientStop { Offset = 0, Color = Windows.UI.Color.FromArgb(232, 255, 255, 255) });
        hoverOrbitGlowBrush.GradientStops.Add(new GradientStop { Offset = .34, Color = Windows.UI.Color.FromArgb(110, 255, 255, 255) });
        hoverOrbitGlowBrush.GradientStops.Add(new GradientStop { Offset = .68, Color = Windows.UI.Color.FromArgb(28, 255, 255, 255) });
        hoverOrbitGlowBrush.GradientStops.Add(new GradientStop { Offset = 1, Color = Windows.UI.Color.FromArgb(0, 255, 255, 255) });
        hoverOrbitGlow = new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = 28, Height = 28, Fill = hoverOrbitGlowBrush, Opacity = 0, IsHitTestVisible = false
        };
        Canvas.SetLeft(hoverOrbitGlow, 46); Canvas.SetTop(hoverOrbitGlow, 46);
        hoverEffectRoot.Children.Add(hoverOrbitGlow);

        hoverOrbitHead = new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = 5.6, Height = 5.6, Fill = hoverOrbitHeadBrush, Opacity = 0, IsHitTestVisible = false
        };
        Canvas.SetLeft(hoverOrbitHead, 57.2); Canvas.SetTop(hoverOrbitHead, 57.2);
        hoverEffectRoot.Children.Add(hoverOrbitHead);

        InitAuroraBrush(hoverAuroraBrushA, new Point(.45, .4), .55);
        InitAuroraBrush(hoverAuroraBrushB, new Point(.5, .5), .6);
        InitAuroraBrush(hoverAuroraBrushC, new Point(.5, .5), .6);

        hoverAuroraA = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 110, Height = 110, Fill = hoverAuroraBrushA, Opacity = 0, IsHitTestVisible = false };
        hoverAuroraB = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 96, Height = 96, Fill = hoverAuroraBrushB, Opacity = 0, IsHitTestVisible = false };
        hoverAuroraC = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 72, Height = 72, Fill = hoverAuroraBrushC, Opacity = 0, IsHitTestVisible = false };
        Canvas.SetLeft(hoverAuroraA, 4); Canvas.SetTop(hoverAuroraA, 4);
        Canvas.SetLeft(hoverAuroraB, 6); Canvas.SetTop(hoverAuroraB, 6);
        Canvas.SetLeft(hoverAuroraC, 48); Canvas.SetTop(hoverAuroraC, 46);

        var auraLayer = new Canvas { Width = 120, Height = 120, RenderTransformOrigin = new Point(.5, .5), IsHitTestVisible = false };
        var auraGroup = new TransformGroup();
        auraGroup.Children.Add(hoverAuroraScale);
        auraGroup.Children.Add(hoverAuroraRotate);
        auraLayer.RenderTransform = auraGroup;
        auraLayer.Children.Add(hoverAuroraA);
        auraLayer.Children.Add(hoverAuroraB);
        auraLayer.Children.Add(hoverAuroraC);
        hoverAuroraLayer = auraLayer;
        hoverEffectRoot.Children.Insert(1, auraLayer);

        double auraStart = 200 * Math.PI / 180, auraEnd = 320 * Math.PI / 180, auraRadius = 28;
        var crescentFigure = new PathFigure
        {
            StartPoint = new Point(60 + auraRadius * Math.Cos(auraStart), 60 + auraRadius * Math.Sin(auraStart)),
            IsClosed = false
        };
        crescentFigure.Segments.Add(new ArcSegment
        {
            Size = new Size(auraRadius, auraRadius), SweepDirection = SweepDirection.Clockwise,
            IsLargeArc = false, Point = new Point(60 + auraRadius * Math.Cos(auraEnd), 60 + auraRadius * Math.Sin(auraEnd))
        });
        var crescentGeometry = new PathGeometry(); crescentGeometry.Figures.Add(crescentFigure);
        hoverAuroraCrescent = new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = crescentGeometry, Stroke = hoverEffectCompanion, StrokeThickness = 1.5,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Fill = transparent, Opacity = 0, IsHitTestVisible = false
        };
        hoverEffectRoot.Children.Add(hoverAuroraCrescent);

        var bloom = new Storyboard();
        AddHoverWave(bloom, hoverRipple1, hoverRipple1Scale, 0, .16, 1300);
        AddHoverWave(bloom, hoverRipple2, hoverRipple2Scale, 240, .42, 1300);
        hoverBloomStoryboard = bloom;

        hoverEffectLayer.Children.Add(hoverEffectRoot);
        surface.Children.Add(hoverEffectLayer);
        UpdateHoverEffectTheme();
    }

    static Microsoft.UI.Xaml.Shapes.Path CreateOrbitArc(double radius, Brush stroke, double thickness, out PathFigure? figure, out ArcSegment? segment)
    {
        figure = new PathFigure { StartPoint = new Point(60, 60 - radius), IsClosed = false };
        segment = new ArcSegment
        {
            Size = new Size(radius, radius), SweepDirection = SweepDirection.Clockwise,
            IsLargeArc = false, Point = new Point(60, 60 - radius)
        };
        figure.Segments.Add(segment);
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = geometry, Stroke = stroke, StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Fill = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Opacity = 0, IsHitTestVisible = false
        };
    }

    static Microsoft.UI.Xaml.Shapes.Path CreateOrbitTrail(out PathFigure? figure, out PolyLineSegment? segment)
    {
        figure = new PathFigure { StartPoint = new Point(60, 40), IsClosed = true, IsFilled = true };
        segment = new PolyLineSegment();
        // Reuse the strip's points on each frame instead of allocating geometry.
        for (int i = 0; i < 65; i++) segment.Points.Add(new Point(60, 40));
        figure.Segments.Add(segment);
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        var fill = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute };
        foreach (double offset in new[] { 0d, .3, .65, 1d })
            fill.GradientStops.Add(new GradientStop { Offset = offset });
        return new Microsoft.UI.Xaml.Shapes.Path
        {
            Width = 120, Height = 120, Data = geometry, Fill = fill,
            Opacity = 0, IsHitTestVisible = false
        };
    }

    static void AddHoverWave(Storyboard storyboard, Microsoft.UI.Xaml.Shapes.Ellipse ripple, ScaleTransform scale, double delayMs, double peakOpacity, double durationMs)
    {
        var begin = TimeSpan.FromMilliseconds(delayMs);
        var duration = new Duration(TimeSpan.FromMilliseconds(durationMs));
        var growEase = new CubicEase { EasingMode = EasingMode.EaseOut };
        foreach (string property in new[] { "ScaleX", "ScaleY" })
        {
            var grow = new DoubleAnimationUsingKeyFrames { BeginTime = begin, Duration = duration };
            grow.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = .9, EasingFunction = growEase });
            grow.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(durationMs), Value = 2.3, EasingFunction = growEase });
            Storyboard.SetTarget(grow, scale); Storyboard.SetTargetProperty(grow, property);
            storyboard.Children.Add(grow);
        }
        var fade = new DoubleAnimationUsingKeyFrames { BeginTime = begin, Duration = duration };
        fade.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = 0 });
        fade.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(90), Value = peakOpacity, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        fade.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(540), Value = peakOpacity * .45, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        fade.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(durationMs), Value = 0, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        Storyboard.SetTarget(fade, ripple); Storyboard.SetTargetProperty(fade, "Opacity");
        storyboard.Children.Add(fade);
    }

    void UpdateHoverEffectTheme()
    {
        bool dark = surface.ActualTheme == ElementTheme.Dark;
        if (surface.ActualTheme == ElementTheme.Default) dark = !settings.AutomaticAppearance && settings.NightMode;
        bool pale = !dark && (desktopSource is null || !desktopSource.IsReady || desktopSource.Luminance > .62);
        if (hoverEffectDark == dark && hoverEffectPale == pale) return;
        hoverEffectDark = dark;
        hoverEffectPale = pale;
        Windows.UI.Color accent = dark
            ? Windows.UI.Color.FromArgb(214, 255, 255, 255)
            : Windows.UI.Color.FromArgb(238, 255, 255, 255);
        Windows.UI.Color companion;
        Windows.UI.Color halo;
        int[] alphas;
        if (dark)
        {
            companion = Windows.UI.Color.FromArgb(160, 216, 234, 252);
            halo = Windows.UI.Color.FromArgb(255, 255, 255, 255);
            alphas = new[] { 62, 28, 10, 2, 0 };
        }
        else if (pale)
        {
            companion = Windows.UI.Color.FromArgb(255, 66, 98, 142);
            halo = Windows.UI.Color.FromArgb(255, 84, 124, 174);
            alphas = new[] { 96, 46, 18, 4, 0 };
        }
        else
        {
            companion = Windows.UI.Color.FromArgb(255, 104, 134, 168);
            halo = Windows.UI.Color.FromArgb(255, 112, 144, 182);
            alphas = new[] { 58, 26, 10, 2, 0 };
        }
        hoverEffectAccent.Color = accent;
        hoverEffectCompanion.Color = companion;
        if (hoverReadyRing != null) hoverReadyRing.Stroke = pale ? hoverEffectCompanion : hoverEffectAccent;
        if (hoverRipple2 != null) hoverRipple2.Stroke = pale ? hoverEffectCompanion : hoverEffectAccent;

        Windows.UI.Color orbitColor;
        Windows.UI.Color orbitRing;
        Windows.UI.Color orbitHead;
        int[] glowAlphas;
        if (dark)
        {
            orbitColor = Windows.UI.Color.FromArgb(255, 214, 238, 255);
            orbitRing = Windows.UI.Color.FromArgb(110, 186, 222, 252);
            orbitHead = Microsoft.UI.Colors.White;
            glowAlphas = new[] { 220, 96, 22, 0 };
        }
        else if (pale)
        {
            orbitColor = Windows.UI.Color.FromArgb(255, 48, 116, 214);
            orbitRing = Windows.UI.Color.FromArgb(155, 76, 122, 184);
            orbitHead = Windows.UI.Color.FromArgb(255, 28, 86, 188);
            glowAlphas = new[] { 168, 68, 14, 0 };
        }
        else
        {
            orbitColor = Windows.UI.Color.FromArgb(255, 82, 152, 232);
            orbitRing = Windows.UI.Color.FromArgb(140, 112, 164, 218);
            orbitHead = Windows.UI.Color.FromArgb(255, 56, 122, 216);
            glowAlphas = new[] { 185, 78, 18, 0 };
        }
        hoverOrbitInk.Color = orbitColor;
        hoverOrbitRingBrush.Color = orbitRing;
        hoverOrbitHeadBrush.Color = orbitHead;
        foreach (var path in new[] { hoverOrbitTrail, hoverOrbitTrailSoft })
        {
            if (path?.Fill is not LinearGradientBrush fill) continue;
            int[] opacity = { 0, 30, 130, 245 };
            for (int i = 0; i < opacity.Length; i++)
                fill.GradientStops[i].Color = Windows.UI.Color.FromArgb((byte)opacity[i], orbitColor.R, orbitColor.G, orbitColor.B);
        }
        if (hoverEffectStyle == HoverEffects.Orbit)
        {
            if (hoverReadyRing != null) hoverReadyRing.Stroke = hoverOrbitRingBrush;
            if (hoverReadyRingOuter != null) hoverReadyRingOuter.Stroke = hoverOrbitRingBrush;
        }
        if (hoverOrbitGlowBrush.GradientStops.Count == 4)
        {
            Windows.UI.Color glow = orbitColor;
            for (int i = 0; i < 4; i++)
                hoverOrbitGlowBrush.GradientStops[i].Color = Windows.UI.Color.FromArgb((byte)glowAlphas[i], glow.R, glow.G, glow.B);
        }
        if (hoverEffectHalo.GradientStops.Count == 5)
        {
            for (int i = 0; i < 5; i++)
                hoverEffectHalo.GradientStops[i].Color = Windows.UI.Color.FromArgb((byte)alphas[i], halo.R, halo.G, halo.B);
        }
        if (dark)
        {
            SetAuroraBrush(hoverAuroraBrushA, 224, 244, 255, 108, 36);
            SetAuroraBrush(hoverAuroraBrushB, 128, 206, 255, 112, 34);
            SetAuroraBrush(hoverAuroraBrushC, 255, 210, 156, 88, 26);
        }
        else if (pale)
        {
            SetAuroraBrush(hoverAuroraBrushA, 94, 138, 236, 126, 44);
            SetAuroraBrush(hoverAuroraBrushB, 42, 168, 224, 118, 40);
            SetAuroraBrush(hoverAuroraBrushC, 238, 152, 92, 104, 34);
        }
        else
        {
            SetAuroraBrush(hoverAuroraBrushA, 126, 174, 245, 106, 36);
            SetAuroraBrush(hoverAuroraBrushB, 74, 182, 238, 106, 34);
            SetAuroraBrush(hoverAuroraBrushC, 246, 176, 118, 90, 28);
        }
    }

    static void InitAuroraBrush(RadialGradientBrush brush, Point origin, double midOffset)
    {
        brush.Center = new Point(.5, .5);
        brush.GradientOrigin = origin;
        brush.RadiusX = brush.RadiusY = .5;
        brush.GradientStops.Add(new GradientStop { Offset = 0 });
        brush.GradientStops.Add(new GradientStop { Offset = midOffset });
        brush.GradientStops.Add(new GradientStop { Offset = 1 });
    }

    static void SetAuroraBrush(RadialGradientBrush brush, byte r, byte g, byte b, byte centerAlpha, byte midAlpha)
    {
        if (brush.GradientStops.Count != 3) return;
        brush.GradientStops[0].Color = Windows.UI.Color.FromArgb(centerAlpha, r, g, b);
        brush.GradientStops[1].Color = Windows.UI.Color.FromArgb(midAlpha, r, g, b);
        brush.GradientStops[2].Color = Windows.UI.Color.FromArgb(0, r, g, b);
    }

    void ApplyHoverEffectStyle(bool ready)
    {
        string style = hoverEffectStyle;
        if (hoverReadyRing != null) hoverReadyRing.Stroke = style == HoverEffects.Orbit ? hoverOrbitRingBrush : hoverEffectPale ? hoverEffectCompanion : hoverEffectAccent;
        if (hoverReadyRingOuter != null) hoverReadyRingOuter.Stroke = style == HoverEffects.Orbit ? hoverOrbitRingBrush : hoverEffectCompanion;
        if (hoverRipple2 != null) hoverRipple2.Stroke = hoverEffectPale ? hoverEffectCompanion : hoverEffectAccent;
        if (hoverReadyRing != null) hoverReadyRing.Opacity = 0;
        if (hoverReadyRingOuter != null) hoverReadyRingOuter.Opacity = 0;
        hoverReadyScale.ScaleX = hoverReadyScale.ScaleY = 1;
        hoverReadyOuterScale.ScaleX = hoverReadyOuterScale.ScaleY = 1;
        if (hoverRipple2 != null) hoverRipple2.Visibility = style == HoverEffects.Halo ? Visibility.Collapsed : Visibility.Visible;
        if (ready) return;
        if (hoverHaloVisual != null) hoverHaloVisual.Opacity = .12;
        hoverHaloScale.ScaleX = hoverHaloScale.ScaleY = 1;
        if (hoverRipple1 != null) { hoverRipple1.Opacity = 0; if (hoverRipple1Scale != null) hoverRipple1Scale.ScaleX = hoverRipple1Scale.ScaleY = 1; }
        if (hoverRipple2 != null) { hoverRipple2.Opacity = 0; if (hoverRipple2Scale != null) hoverRipple2Scale.ScaleX = hoverRipple2Scale.ScaleY = 1; }
    }

    void ResetHoverEffectVisuals()
    {
        if (hoverReadyRing != null) hoverReadyRing.Opacity = 0;
        if (hoverReadyRingOuter != null) hoverReadyRingOuter.Opacity = 0;
        if (hoverOrbitTrack != null) hoverOrbitTrack.Opacity = 0;
        if (hoverOrbitProgress != null) hoverOrbitProgress.Opacity = 0;
        if (hoverOrbitTrail != null) hoverOrbitTrail.Opacity = 0;
        if (hoverOrbitTrailSoft != null) hoverOrbitTrailSoft.Opacity = 0;
        if (hoverOrbitHead != null) hoverOrbitHead.Opacity = 0;
        if (hoverOrbitGlow != null) hoverOrbitGlow.Opacity = 0;
        if (hoverAuroraA != null) hoverAuroraA.Opacity = 0;
        if (hoverAuroraB != null) hoverAuroraB.Opacity = 0;
        if (hoverAuroraC != null) hoverAuroraC.Opacity = 0;
        if (hoverAuroraCrescent != null) hoverAuroraCrescent.Opacity = 0;
        hoverAuroraScale.ScaleX = hoverAuroraScale.ScaleY = 1;
        hoverAuroraRotate.Angle = 0;
        hoverReadyScale.ScaleX = hoverReadyScale.ScaleY = 1;
        hoverReadyOuterScale.ScaleX = hoverReadyOuterScale.ScaleY = 1;
        if (hoverRipple1 != null) { hoverRipple1.Opacity = 0; if (hoverRipple1Scale != null) hoverRipple1Scale.ScaleX = hoverRipple1Scale.ScaleY = 1; }
        if (hoverRipple2 != null) { hoverRipple2.Opacity = 0; if (hoverRipple2Scale != null) hoverRipple2Scale.ScaleX = hoverRipple2Scale.ScaleY = 1; }
        if (hoverHaloVisual != null) hoverHaloVisual.Opacity = .12;
        hoverHaloScale.ScaleX = hoverHaloScale.ScaleY = 1;
        hoverEffectRoot.Opacity = 0;
    }

    void ShowHoverEffect(string style, long startTick)
    {
        hoverEffectStyle = HoverEffects.Normalize(style);
        hoverEffectStartTick = startTick;
        hoverEffectStartMs = elapsed.Elapsed.TotalMilliseconds - Math.Max(0L, Environment.TickCount64 - startTick);
        hoverEffectReady = false;
        hoverBloomStoryboard?.Stop();
        UpdateHoverEffectTheme();
        ResetHoverEffectVisuals();
        ApplyHoverEffectStyle(false);
        hoverEffectTransform.ScaleX = hoverEffectTransform.ScaleY = (float)PhysicalScale;
        if (TryGetHoverPoint(out Point point))
        {
            hoverEffectTransform.TranslateX = point.X - 60;
            hoverEffectTransform.TranslateY = point.Y - 60;
        }
        hoverEffectLayer.Visibility = Visibility.Visible;
        hoverEffectVisible = true;
        if (!hoverEffectLoopActive)
        {
            hoverEffectLoopActive = true;
            CompositionTarget.Rendering += AnimateHoverEffect;
        }
    }

    void HideHoverEffect()
    {
        if (!hoverEffectVisible && hoverEffectLayer.Visibility == Visibility.Collapsed) return;
        hoverEffectVisible = false;
        hoverEffectReady = false;
        if (hoverEffectLoopActive)
        {
            CompositionTarget.Rendering -= AnimateHoverEffect;
            hoverEffectLoopActive = false;
        }
        hoverBloomStoryboard?.Stop();
        hoverEffectLayer.Visibility = Visibility.Collapsed;
        ResetHoverEffectVisuals();
    }

    void EnsureHoverEffect(long startTick)
    {
        if (!uiSettings.AnimationsEnabled)
        {
            HideHoverEffect();
            return;
        }
        string style = HoverEffects.Normalize(settings.HoverEffect);
        if (!hoverEffectVisible || hoverEffectStyle != style) ShowHoverEffect(style, startTick);
    }

    void SetHoverEffectReady()
    {
        if (!hoverEffectVisible || hoverEffectReady) return;
        hoverEffectReady = true;
        hoverEffectReadyAt = Environment.TickCount64;
        hoverEffectReadyMs = elapsed.Elapsed.TotalMilliseconds;
        UpdateHoverEffectTheme();
        ApplyHoverEffectStyle(true);
        if (hoverRipple1 != null) { hoverRipple1.Opacity = 0; if (hoverRipple1Scale != null) hoverRipple1Scale.ScaleX = hoverRipple1Scale.ScaleY = .9; }
        if (hoverRipple2 != null) { hoverRipple2.Opacity = 0; if (hoverRipple2Scale != null) hoverRipple2Scale.ScaleX = hoverRipple2Scale.ScaleY = .9; }
        hoverBloomStoryboard?.Stop();
        if (hoverEffectStyle == HoverEffects.Orbit || hoverEffectStyle == HoverEffects.Aurora)
        {
            if (hoverRipple1 != null) { hoverRipple1.Opacity = 0; if (hoverRipple1Scale != null) hoverRipple1Scale.ScaleX = hoverRipple1Scale.ScaleY = 1; }
            if (hoverRipple2 != null) { hoverRipple2.Opacity = 0; if (hoverRipple2Scale != null) hoverRipple2Scale.ScaleX = hoverRipple2Scale.ScaleY = 1; }
            if (hoverOrbitProgress != null) hoverOrbitProgress.Opacity = 0;
        }
        else
        {
            hoverBloomStoryboard?.Begin();
        }
    }

    void AnimateHoverEffect(object? sender, object args)
    {
        if (disposed || !hoverEffectVisible || !settings.MouseClickThrough || startupMaskActive || exiting || !IsWindowVisible(hwnd))
        {
            HideHoverEffect();
            return;
        }
        if (!TryGetHoverPoint(out Point point) || point.X < 0 || point.Y < 0 || point.X > surface.ActualWidth || point.Y > surface.ActualHeight)
        {
            HideHoverEffect();
            return;
        }
        if (hoverEffectReady)
        {
            hoverEffectTransform.TranslateX = point.X - 60;
            hoverEffectTransform.TranslateY = point.Y - 60;
        }
        double nowMs = elapsed.Elapsed.TotalMilliseconds;
        double hoverElapsedMs = Math.Max(0, nowMs - hoverEffectStartMs);
        UpdateHoverEffectTheme();
        hoverEffectRoot.Opacity = Math.Min(1, hoverElapsedMs / 180.0);
        string style = hoverEffectStyle;
        if (!hoverEffectReady)
        {
            double progress = Math.Clamp(hoverElapsedMs / (HoverDragDelaySeconds * 1000.0), 0, 1);
            if (style == HoverEffects.Halo)
            {
                if (hoverHaloVisual != null) hoverHaloVisual.Opacity = .12 + .4 * progress;
            }
            else if (style == HoverEffects.Orbit)
            {
                if (hoverOrbitTrack != null) hoverOrbitTrack.Opacity = .4;
                UpdateOrbit(-Math.PI / 2 + progress * Math.PI * 2, 1.1 + .4 * progress, .5 + .5 * progress);
                UpdateOrbitProgress(progress);
                if (hoverHaloVisual != null) hoverHaloVisual.Opacity = 0;
            }
            else
            {
                hoverAuroraScale.ScaleX = hoverAuroraScale.ScaleY = .82 + .18 * progress;
                hoverAuroraRotate.Angle = progress * 26;
                if (hoverAuroraA != null) hoverAuroraA.Opacity = .22 + .4 * progress;
                if (hoverAuroraB != null) hoverAuroraB.Opacity = .22 + .42 * progress;
                if (hoverAuroraC != null) hoverAuroraC.Opacity = .18 + .36 * progress;
                if (hoverAuroraCrescent != null) hoverAuroraCrescent.Opacity = .06 + .2 * progress;
                if (hoverHaloVisual != null) hoverHaloVisual.Opacity = hoverEffectPale ? .05 + .03 * progress : 0;
            }
        }
        else
        {
            double readyElapsed = Math.Max(0, nowMs - hoverEffectReadyMs);

            double appear = 1 - Math.Pow(1 - Math.Clamp(readyElapsed / 340.0, 0, 1), 3);
            double breath = .5 + .5 * Math.Sin(readyElapsed / 2600.0 * Math.PI * 2);
            if (hoverReadyRing != null)
            {
                hoverReadyRing.Opacity = .46 * appear * (.9 + .1 * breath);
                hoverReadyScale.ScaleX = hoverReadyScale.ScaleY = .92 + .08 * appear + .012 * breath;
            }
            if (hoverReadyRingOuter != null)
            {
                hoverReadyRingOuter.Opacity = .16 * appear * (.7 + .3 * breath);
                hoverReadyOuterScale.ScaleX = hoverReadyOuterScale.ScaleY = .95 + .05 * appear + .03 * breath;
            }
            if (hoverHaloVisual != null)
            {
                double from = style == HoverEffects.Halo ? .52 : .30;
                double to = style == HoverEffects.Halo ? .62 : .44;
                hoverHaloVisual.Opacity = from + (to - from) * appear + .03 * breath;
                hoverHaloScale.ScaleX = hoverHaloScale.ScaleY = 1 + .025 * appear + .015 * breath;
            }
            if (style == HoverEffects.Orbit)
            {
                // Keep the light orbiting while its tail recedes to a point and grows back.
                double tailWave = Math.Clamp((.5 + .5 * Math.Cos(readyElapsed / 3000.0 * Math.PI * 2) - .12) / .88, 0, 1);
                double tailLength = 1.7 * tailWave * tailWave * (3 - 2 * tailWave);
                UpdateOrbit(-Math.PI / 2 + readyElapsed * .0017, tailLength, .9 * appear + .08 * breath);
                if (hoverOrbitProgress != null) hoverOrbitProgress.Opacity = 0;
                if (hoverOrbitTrack != null) hoverOrbitTrack.Opacity = .4 * appear + .04 * breath;
                if (hoverReadyRing != null) hoverReadyRing.Opacity = .32 * appear * (.9 + .1 * breath);
                if (hoverReadyRingOuter != null) hoverReadyRingOuter.Opacity = .14 * appear * (.7 + .3 * breath);
                if (hoverHaloVisual != null) hoverHaloVisual.Opacity = 0;
            }
            else if (style == HoverEffects.Aurora)
            {
                if (hoverReadyRing != null) hoverReadyRing.Opacity = (hoverEffectPale ? .1 : .04) * appear * (.9 + .1 * breath);
                if (hoverReadyRingOuter != null) hoverReadyRingOuter.Opacity = (hoverEffectPale ? .06 : .03) * appear;
                if (hoverHaloVisual != null) hoverHaloVisual.Opacity = hoverEffectPale ? .07 + .02 * breath : 0;
                hoverAuroraScale.ScaleX = hoverAuroraScale.ScaleY = 1.05 + .06 * breath;
                hoverAuroraRotate.Angle = readyElapsed * .012;
                if (hoverAuroraA != null) hoverAuroraA.Opacity = .65 * appear + .06 * breath;
                if (hoverAuroraB != null) hoverAuroraB.Opacity = .6 * appear + .05 * breath;
                if (hoverAuroraC != null) hoverAuroraC.Opacity = .5 * appear + .05 * breath;
                if (hoverAuroraCrescent != null) hoverAuroraCrescent.Opacity = .22 * appear + .04 * breath;
            }
        }
    }

    void UpdateOrbit(double angle, double trail, double headOpacity)
    {
        if (hoverOrbitHead == null || hoverOrbitGlow == null) return;
        double x = 60 + 20 * Math.Cos(angle);
        double y = 60 + 20 * Math.Sin(angle);
        Canvas.SetLeft(hoverOrbitHead, x - hoverOrbitHead.Width / 2);
        Canvas.SetTop(hoverOrbitHead, y - hoverOrbitHead.Height / 2);
        Canvas.SetLeft(hoverOrbitGlow, x - hoverOrbitGlow.Width / 2);
        Canvas.SetTop(hoverOrbitGlow, y - hoverOrbitGlow.Height / 2);
        hoverOrbitHead.Opacity = headOpacity;
        hoverOrbitGlow.Opacity = headOpacity * (hoverEffectPale ? .55 : .9);
        UpdateOrbitTrail(hoverOrbitTrailFigure, hoverOrbitTrailSegment, hoverOrbitTrail, angle, trail, headOpacity * .95, 3.8);
        UpdateOrbitTrail(hoverOrbitTrailSoftFigure, hoverOrbitTrailSoftSegment, hoverOrbitTrailSoft, angle, trail, headOpacity * .2, 7);
    }

    static void UpdateOrbitTrail(PathFigure? figure, PolyLineSegment? segment, Microsoft.UI.Xaml.Shapes.Path? path, double angle, double trail, double opacity, double width)
    {
        if (figure == null || segment == null || path == null) return;
        if (trail < .02 || opacity < .005)
        {
            path.Opacity = 0;
            return;
        }
        double start = angle - trail;
        figure.StartPoint = new Point(60 + 20 * Math.Cos(start), 60 + 20 * Math.Sin(start));
        for (int i = 1; i <= 32; i++)
        {
            double t = i / 32.0, at = start + trail * t;
            double radius = 20 + width * .5 * Math.Pow(t, .85);
            segment.Points[i - 1] = new Point(60 + radius * Math.Cos(at), 60 + radius * Math.Sin(at));
        }
        for (int i = 32; i >= 0; i--)
        {
            double t = i / 32.0, at = start + trail * t;
            double radius = 20 - width * .5 * Math.Pow(t, .85);
            segment.Points[64 - i] = new Point(60 + radius * Math.Cos(at), 60 + radius * Math.Sin(at));
        }
        if (path.Fill is LinearGradientBrush fill)
        {
            fill.StartPoint = figure.StartPoint;
            fill.EndPoint = new Point(60 + 20 * Math.Cos(angle), 60 + 20 * Math.Sin(angle));
        }
        path.Opacity = opacity;
    }

    void UpdateOrbitProgress(double progress)
    {
        if (hoverOrbitProgress == null || hoverOrbitProgressFigure == null || hoverOrbitProgressSegment == null) return;
        progress = Math.Clamp(progress, 0, 1);
        double end = -Math.PI / 2 + progress * Math.PI * 2;
        hoverOrbitProgressFigure.StartPoint = new Point(60, 40);
        hoverOrbitProgressSegment.Point = new Point(60 + 20 * Math.Cos(end), 60 + 20 * Math.Sin(end));
        hoverOrbitProgressSegment.IsLargeArc = progress > .5;
        hoverOrbitProgress.Opacity = progress > .02 ? (hoverEffectPale ? .36 : .24) : 0;
    }

    bool TryGetHoverPoint(out Point point)
    {
        point = default;
        var origin = new Win32Point();
        if (!GetCursorPos(out Win32Point cursor) || !ClientToScreen(hwnd, ref origin)) return false;
        double dpi = Math.Max(96, GetDpiForWindow(hwnd)) / 96.0;
        point = new Point((cursor.X - origin.X) / dpi, (cursor.Y - origin.Y) / dpi);
        return true;
    }

}
