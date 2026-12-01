using System;
using System.Threading;

namespace OffWorkWidget.WinUI;

// Call on a worker thread: PrintWindow is synchronous and depends on the source app.
// Captures windows below the widget, and seamless desktop wallpaper for uncovered areas.
internal static partial class WindowBackdropCapture
{
    internal sealed class Frame
    {
        internal int Width { get; init; }
        internal int Height { get; init; }
        internal byte[] PixelsBGRA { get; init; } = Array.Empty<byte>();
        internal int CapturedWindows { get; init; }
        internal string? Error { get; init; }
        internal bool PendingRegion { get; init; }
        internal bool LiveUpdates { get; init; }
        internal int ScreenX { get; init; }
        internal int ScreenY { get; init; }
        internal ulong LayoutStamp { get; init; }
        internal IntPtr[] SourceWindows { get; init; } = Array.Empty<IntPtr>();
        internal bool IsDirectGpu { get; init; }
        internal long DirectGpuSerial { get; init; }
        internal int DirectGpuSrcX { get; init; }
        internal int DirectGpuSrcY { get; init; }
        internal bool Success => Error == null && (PixelsBGRA.Length != 0 || IsDirectGpu);
    }

    internal readonly struct DirectGpuCandidate : IDisposable
    {
        internal readonly IntPtr Window;
        internal readonly CompositorWindowCapture.GpuFrameLease Lease;
        internal readonly int SrcX, SrcY;
        internal readonly long GpuSerial;
        internal readonly ulong LayoutStamp;
        internal DirectGpuCandidate(IntPtr window, CompositorWindowCapture.GpuFrameLease lease,
            int srcX, int srcY, long gpuSerial, ulong layoutStamp)
        {
            Window = window; Lease = lease; SrcX = srcX; SrcY = srcY;
            GpuSerial = gpuSerial; LayoutStamp = layoutStamp;
        }
        public void Dispose() => Lease?.Dispose();
    }

    // Geometry-only probe: no PrintWindow, graphics device creation or pixel readback.
    internal static ulong GetLayoutStamp(IntPtr excludedHandle, int x, int y, int width, int height)
        => GetLayoutStamp(excludedHandle, x, y, width, height, out _);

    internal static ulong GetLayoutStamp(IntPtr excludedHandle, int x, int y, int width, int height, out ulong order)
    {
        ulong stamp = 14695981039346656037UL;
        ulong stack = stamp;
        bool passedSelf = false;
        var target = new Rect(x, y, x + width, y + height);
        void Mix(long value) { unchecked { stamp = (stamp ^ (ulong)value) * 1099511628211UL; } }
        EnumWindows((window, _) =>
        {
            if (!passedSelf) { if (window == excludedHandle) passedSelf = true; return true; }
            if (!IsWindowVisible(window) || IsIconic(window)) return true;
            // Reject off-target windows with the cheap screen rect before asking DWM;
            // the extended-frame query is a synchronous cross-process call.
            if (!GetWindowRect(window, out Rect native) || !Intersect(target, native, out Rect _)) return true;
            if (IsDesktopWindow(window))
            {
                // During Show Desktop (Win+D), Windows raises the desktop host (WorkerW/Progman
                // owning SHELLDLL_DefView) above windows that stay unminimized (e.g. apps with
                // open modal dialogs such as SSMS). Stop here so windows behind the desktop
                // are neither hashed nor sampled.
                if (!IsCloaked(window) && IsDesktopShellHost(window)) return false;
                return true;
            }
            if (IsCloaked(window) || !GetWindowVisualBounds(window, out Rect bounds) || !Intersect(target, bounds, out Rect overlap)) return true;
            Mix(window.ToInt64());
            unchecked { stack = (stack ^ (ulong)window.ToInt64()) * 1099511628211UL; }
            Mix(bounds.Left); Mix(bounds.Top); Mix(bounds.Right); Mix(bounds.Bottom);
            return true;
        }, IntPtr.Zero);
        order = stack;
        return stamp;
    }

    // A pending replacement must not keep pixels from a source that left the desktop.
    internal static bool CanReuseFrame(Frame frame) => Array.TrueForAll(frame.SourceWindows, IsWindowAvailable);

    // Even a desktop-only snapshot becomes stale when a window enters its screen region.
    internal static bool CanReuseFrame(Frame frame, IntPtr excludedHandle, int x, int y, int width, int height) =>
        !frame.PendingRegion && frame.ScreenX == x && frame.ScreenY == y &&
        frame.Width == width && frame.Height == height && CanReuseFrame(frame) &&
        frame.LayoutStamp == GetLayoutStamp(excludedHandle, x, y, width, height);

    internal static bool FrameCovers(Frame frame, int x, int y, int width, int height) =>
        frame.Success && width > 0 && height > 0 && x >= frame.ScreenX && y >= frame.ScreenY &&
        (long)x + width <= (long)frame.ScreenX + frame.Width &&
        (long)y + height <= (long)frame.ScreenY + frame.Height;

    internal static bool IsWindowAvailable(IntPtr window) =>
        IsWindow(window) && IsWindowVisible(window) && !IsIconic(window) && !IsCloaked(window);

    // On Windows 10, do not ask Chromium to repaint while its GPU capture is unavailable.
    // The previous complete scene is retained until a compositor frame is ready.
    // Store packages require explicit Borderless capture consent via GraphicsCaptureAccess.RequestAccessAsync;
    // keep WGC disabled until Allowed is returned so a yellow border is never shown.
    private static volatile bool storeBorderlessWgcAuthorized;
    private static readonly bool disableWgcForTest = Environment.GetEnvironmentVariable("OFFWORKWIDGET_DISABLE_WGC") == "1";
    internal static bool AllowBorderlessWgc =>
        !disableWgcForTest &&
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) &&
        (!StoreEnvironment.IsPackaged || storeBorderlessWgcAuthorized);

    internal static void SetStoreBorderlessWgcAuthorized(bool authorized)
        => storeBorderlessWgcAuthorized = authorized;

    internal static bool AvoidBrowserPrintFallback(string className, bool windows11OrNewer) =>
        OverlayFilterPolicy.AvoidShellPrintFallback(className, windows11OrNewer);

    // Diagnostic: the window/reason that kept the last frame incomplete.
    internal static string? LastPendingReason;

    internal static Frame CaptureAt(IntPtr excludedHandle, int targetX, int targetY, int width, int height,
        byte[]? reusableOutput = null, byte[]? sliceBuffer = null, bool preservePendingScene = true,
        bool avoidBlockingSources = false, bool allowPendingFill = false,
        ulong? precomputedLayoutStamp = null, ulong? precomputedSceneOrder = null,
        bool allowPrintFallback = true)
    {
        // Capture underlying windows individually so the widget can remain visible
        // to remote desktop and screenshots without sampling itself.
        int capturedCount = 0;
        try
        {
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
                return Failed("背景采样必须在工作线程执行。", width, height, capturedCount);
            if (width <= 0 || height <= 0 || (long)width * height > 8_000_000)
                return Failed("组件尺寸超出采样范围。", width, height, capturedCount);

            if (TryCaptureScreenExperiment(targetX, targetY, width, height, reusableOutput, precomputedLayoutStamp, out var experimentFrame))
                return experimentFrame!;

            var target = new Rect(targetX, targetY, checked(targetX + width), checked(targetY + height));
            ulong sceneOrder;
            ulong sceneLayout;
            if (precomputedLayoutStamp.HasValue && precomputedSceneOrder.HasValue)
            {
                sceneLayout = precomputedLayoutStamp.Value;
                sceneOrder = precomputedSceneOrder.Value;
            }
            else
            {
                sceneLayout = GetLayoutStamp(excludedHandle, targetX, targetY, width, height, out sceneOrder);
            }

            int outputLength = checked(width * height * 4);
            var output = reusableOutput?.Length == outputLength ? reusableOutput : new byte[outputLength];
            if (ReferenceEquals(output, reusableOutput)) Array.Clear(output);
            if (ReferenceEquals(output, sliceBuffer)) sliceBuffer = null;

            LastPendingReason = null;
            var ctx = new CapturePassContext(excludedHandle, target, width, height, output, sliceBuffer,
                preservePendingScene, avoidBlockingSources, allowPendingFill, allowPrintFallback);

            EnumWindows((window, _) => ProcessWindowLayer(window, ctx), IntPtr.Zero);
            capturedCount = ctx.Captured;

            // A window under the widget that is still warming up is not uncovered
            // desktop wallpaper. Publish a pending frame and let the glass hold the
            // last complete layer instead of flashing a lower layer during fast drags.
            if (ctx.PendingRegion && !allowPendingFill)
                return new Frame { Error = "等待背景裁剪更新。", PendingRegion = true };

            FillUncoveredDesktop(ctx);
            capturedCount = ctx.Captured;

            for (int index = 3; index < output.Length; index += 4) output[index] = 255;

            // Skip the redundant geometry consistency check ONLY while dragging the widget itself;
            // when the widget is stationary and a background window is smoothly sliding across it
            // (`avoidBlockingSources == true`), only abort if the Z-order HWND stack changed mid-capture
            // (`sceneOrder != latestOrder`) — NEVER discard smooth sliding frames just because the
            // moving window shifted a few pixels during the 1-3ms composition pass.
            if (!CompositorWindowCapture.HostMoving && (ctx.Captured >= 2 || ctx.PendingRegion || ctx.Captured != ctx.LiveSources))
            {
                ulong latestLayout = GetLayoutStamp(excludedHandle, targetX, targetY, width, height, out ulong latestOrder);
                bool layoutShifted = !avoidBlockingSources && sceneLayout != latestLayout;
                if (sceneOrder != latestOrder || layoutShifted)
                    return new Frame { Error = "背景窗口位置已变化。", PendingRegion = true };
            }

            return new Frame
            {
                Width = width,
                Height = height,
                PixelsBGRA = output,
                CapturedWindows = ctx.Captured,
                LiveUpdates = !ctx.PendingRegion && ctx.Captured > 0 && ctx.Captured == ctx.LiveSources,
                SourceWindows = ctx.SourceWindows.ToArray(),
                ScreenX = targetX,
                ScreenY = targetY,
                LayoutStamp = sceneLayout,
                PendingRegion = ctx.PendingRegion
            };
        }
        catch (Exception exception)
        {
            return Failed("背景材质采样失败：" + exception.Message, width, height, capturedCount);
        }
    }

    private static bool TryCaptureScreenExperiment(int targetX, int targetY, int width, int height,
        byte[]? reusableOutput, ulong? precomputedLayoutStamp, out Frame? frame)
    {
        frame = null;
        if (!ScreenCaptureExperiment.Enabled && !ScreenCaptureExperiment.RemoteEnabled) return false;

        byte[]? pixels = null;
        bool liveUpdates = false;
        lock (ScreenCaptureExperiment.RemoteGate)
        {
            if (ScreenCaptureExperiment.Enabled && !ScreenCaptureExperiment.AffinityReady)
            {
                frame = Failed("实验采样无法排除挂件，已停止采样。", width, height, 0);
                return true;
            }
            if (ScreenCaptureExperiment.Enabled || ScreenCaptureExperiment.RemoteEnabled)
                pixels = ScreenCaptureExperiment.Capture(targetX, targetY, width, height, out liveUpdates, reusableOutput);
        }
        if (pixels == null) return false;

        frame = new Frame
        {
            Width = width,
            Height = height,
            PixelsBGRA = pixels,
            CapturedWindows = 1,
            ScreenX = targetX,
            ScreenY = targetY,
            LiveUpdates = liveUpdates,
            LayoutStamp = precomputedLayoutStamp ?? 0
        };
        return true;
    }
}
