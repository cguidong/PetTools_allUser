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
    void QueueReminders(int due)
    {
        pendingReminders |= due & 3;
        StartNextReminder();
    }

    void StartNextReminder()
    {
        // Never start a queued reminder during lunch, even if it was queued
        // in the last tick before lunch began.
        if (pendingReminders != 0 && Logic.IsWorkdayLunch(DateTime.Now, settings))
            pendingReminders = 0;
        if (reminderDue != 0 || pendingReminders == 0 || napActive || napPending || startWorkActive || exiting || disposed) return;
        bool water = (pendingReminders & 1) != 0, walk = (pendingReminders & 2) != 0;
        reminderDue = (water ? 1 : 0) | (walk ? 2 : 0);
        pendingReminders = 0;
        // A combined reminder plays the stretch pose first, then the cup-walk pose.
        reminderUntil = DateTime.Now.AddSeconds(reminderDue == 3 ? 22 : 20);
        if (settings.ReminderPopup && !EffectiveStealthMode) ShowReminderPopup(reminderDue);
        GlassProfile.Event("pet-reminder-queued-start " + reminderDue);
        _ = StartReminderAnimation();
    }

    static (string Title, string Message, string Body) ReminderText(int due) => due == 3
        ? ("休息提醒", "起身走走，喝口水吧", "先舒展一下身体，再补充水分。")
        : due == 1
            ? ("喝水提醒", "喝口水，休息一下", "补充水分，让自己舒服一点。")
            : ("活动提醒", "站起来活动一下", "伸伸懒腰，放松一下身体。");

    void ShowReminderPopup(int due)
    {
        if (hiddenForFullscreen || fullscreenAppActive || activitySessionLocked) return;
        Window? popup = null;
        try
        {
            if (reminderPopup != null && refreshReminderPopup != null)
            {
                refreshReminderPopup(due);
                reminderPopup.AppWindow.Show(false);
                return;
            }
            bool dark = SystemTheme.IsDark();
            var reminderText = ReminderText(due);
            popup = new Window { Title = reminderText.Title };
            DesktopAcrylicBackdrop? activeAcrylic = ActiveAcrylicBackdrop.CreateSafeAcrylic();
            static Windows.UI.Color ReminderBgColor(bool isDark, bool connected) => connected
                ? (isDark ? Windows.UI.Color.FromArgb(84, 4, 8, 14) : Windows.UI.Color.FromArgb(34, 92, 104, 120))
                : (isDark ? Windows.UI.Color.FromArgb(250, 34, 34, 38) : Windows.UI.Color.FromArgb(250, 248, 248, 250));
            var background = new SolidColorBrush(ReminderBgColor(dark, activeAcrylic != null));
            var textBrush = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(255, 245, 245, 247) : Windows.UI.Color.FromArgb(255, 28, 28, 30));
            var secondaryBrush = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(255, 172, 172, 180) : Windows.UI.Color.FromArgb(255, 105, 105, 114));
            var panel = new Grid { Padding = new Thickness(22, 16, 22, 18) };
            panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) });
            panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var header = new Grid { Height = 32 };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var headerTitle = new TextBlock { Text = reminderText.Title, Foreground = secondaryBrush, FontSize = 14, VerticalAlignment = VerticalAlignment.Center }; header.Children.Add(headerTitle);
            var dismiss = new Button { Content = new FontIcon { Glyph = "\uE8BB", FontSize = 12 }, Width = 32, Height = 32, MinWidth = 0, Padding = new Thickness(0), CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Foreground = secondaryBrush, BorderThickness = new Thickness(0) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(dismiss, "关闭提醒");
            Grid.SetColumn(dismiss, 1); header.Children.Add(dismiss); panel.Children.Add(header);
            var message = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            var messageTitle = new TextBlock { Text = reminderText.Message, Foreground = textBrush, FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap }; message.Children.Add(messageTitle);
            var messageBody = new TextBlock { Text = reminderText.Body, Foreground = secondaryBrush, FontSize = 14, TextWrapping = TextWrapping.Wrap }; message.Children.Add(messageBody);
            var messageBackground = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(255, 65, 65, 68) : Windows.UI.Color.FromArgb(255, 250, 250, 251));
            var messageCard = new Border { Background = messageBackground, CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 8, 12, 8), VerticalAlignment = VerticalAlignment.Center, Child = message };
            var messageGroup = new StackPanel { MaxWidth = 420, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center };
            messageGroup.Children.Add(messageCard);
            Grid.SetRow(messageGroup, 1); panel.Children.Add(messageGroup);
            var close = new Button { Content = "知道了", HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 88, Height = 36, CornerRadius = new CornerRadius(11), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0, 122, 255)), Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), BorderThickness = new Thickness(0) };
            var owned = popup;
            close.Click += (_, __) => CloseReminderPopup();
            dismiss.Click += (_, __) => CloseReminderPopup();
            messageGroup.Children.Add(close);
            // Use the same antialiased composition contour as the settings window.
            var popupSurface = new Grid { RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light };
            var frostedBackground = new SystemBackdropElement
            {
                CornerRadius = new CornerRadius(24), IsHitTestVisible = false,
                RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light,
                SystemBackdrop = activeAcrylic
            };
            bool popupClosed = false;
            popupSurface.Children.Add(frostedBackground);
            popupSurface.Children.Add(new Border { Background = background, Child = panel });
            popup.Content = popupSurface;
            popup.SystemBackdrop = new WinUIEx.TransparentTintBackdrop(Windows.UI.Color.FromArgb(0, 0, 0, 0));
            WinUIEx.Messaging.WindowMessageMonitor? popupFrameMonitor = null, popupRenderMonitor = null;
            Microsoft.UI.Composition.CompositionRoundedRectangleGeometry? popupGeometry = null;
            IntPtr popupRenderHandle = IntPtr.Zero;
            void PaintPopupFrame(object? sender, WinUIEx.Messaging.WindowMessageEventArgs args)
            {
                if (args.Message.MessageId != 0x0014 ||
                    !GetClientRect(args.Message.Hwnd, out NativeClientRect bounds)) return;
                IntPtr dc = (IntPtr)args.Message.WParam;
                if (dc == IntPtr.Zero || FillRect(dc, ref bounds, GetStockObject(4)) == 0) return;
                args.Result = (IntPtr)1;
                args.Handled = true;
            }
            popup.Closed += (_, __) =>
            {
                popupClosed = true;
                if (popupRenderMonitor != null) { popupRenderMonitor.WindowMessageReceived -= PaintPopupFrame; popupRenderMonitor.Dispose(); }
                if (popupFrameMonitor != null) { popupFrameMonitor.WindowMessageReceived -= PaintPopupFrame; popupFrameMonitor.Dispose(); }
                try { frostedBackground.SystemBackdrop = null; } catch { }
                try { popup.SystemBackdrop = null; } catch { }
                try { Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(popupSurface).Clip = null; } catch { }
                try { popupGeometry?.Dispose(); } catch { }
                try { popup.Content = null; } catch { }
                if (ReferenceEquals(reminderPopup, owned)) { reminderPopup = null; refreshReminderPopup = null; }
            };
            reminderPopup = popup;
            var popupWindow = popup.AppWindow;
            popupWindow.Closing += (_, e) => { if (!exiting && !disposed) { e.Cancel = true; popupWindow.Hide(); } };
            if (popupWindow.Presenter is OverlappedPresenter presenter)
            { presenter.SetBorderAndTitleBar(false, false); presenter.IsResizable = false; presenter.IsMaximizable = false; presenter.IsMinimizable = false; presenter.IsAlwaysOnTop = true; }
            // Win10 does not round borderless windows automatically; match the settings radius in physical pixels.
            IntPtr popupHandle = WinRT.Interop.WindowNative.GetWindowHandle(popup);
            PositionReminderPopup(popupWindow, popupHandle);
            int popupStyle = GetWindowLong(popupHandle, GWL_STYLE);
            SetWindowLong(popupHandle, GWL_STYLE, (popupStyle & ~(0x00C00000 | 0x00040000 | 0x00020000 | 0x00010000)) | WS_POPUP);
            SetWindowPos(popupHandle, IntPtr.Zero, 0, 0, 0, 0, 0x0037);
            int noBorder = -2, ncDisabled = 1, round = 1;
            DwmSetWindowAttribute(popupHandle, 2, ref ncDisabled, 4);
            DwmSetWindowAttribute(popupHandle, 33, ref round, 4);
            DwmSetWindowAttribute(popupHandle, 34, ref noBorder, 4);
            var margins = new GlassMargins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(popupHandle, ref margins);
            popup.ExtendsContentIntoTitleBar = true;
            popup.SetTitleBar(null);
            popupFrameMonitor = new WinUIEx.Messaging.WindowMessageMonitor(popupHandle);
            popupFrameMonitor.WindowMessageReceived += PaintPopupFrame;
            void UpdatePopupContour()
            {
                if (popupClosed) return;
                SetWindowRgn(popupHandle, IntPtr.Zero, false);
                double w = popupSurface.ActualWidth, h = popupSurface.ActualHeight;
                if ((w <= 0 || h <= 0) && GetClientRect(popupHandle, out NativeClientRect bounds))
                {
                    double dpi = Math.Max(96, GetDpiForWindow(popupHandle)) / 96d;
                    w = (bounds.Right - bounds.Left) / dpi; h = (bounds.Bottom - bounds.Top) / dpi;
                }
                if (w > 0 && h > 0)
                {
                    var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(popupSurface);
                    if (popupGeometry == null)
                    {
                        popupGeometry = visual.Compositor.CreateRoundedRectangleGeometry();
                        visual.Clip = visual.Compositor.CreateGeometricClip(popupGeometry);
                    }
                    popupGeometry.Size = new System.Numerics.Vector2((float)w, (float)h);
                    popupGeometry.CornerRadius = new System.Numerics.Vector2(24);
                }
                IntPtr render = FindWindowEx(popupHandle, IntPtr.Zero, "Microsoft.UI.Content.DesktopChildSiteBridge", null);
                if (render != IntPtr.Zero && render != popupRenderHandle)
                {
                    popupRenderMonitor?.Dispose(); popupRenderHandle = render;
                    popupRenderMonitor = new WinUIEx.Messaging.WindowMessageMonitor(render);
                    popupRenderMonitor.WindowMessageReceived += PaintPopupFrame;
                }
                ClearTransparentWindowBackground(popupHandle);
                if (popupRenderHandle != IntPtr.Zero) ClearTransparentWindowBackground(popupRenderHandle);
            }
            popupSurface.Loaded += (_, __) => UpdatePopupContour();
            popupSurface.SizeChanged += (_, __) => UpdatePopupContour();
            UpdatePopupContour();
            refreshReminderPopup = newDue =>
            {
                bool isDark = SystemTheme.IsDark();
                var text = ReminderText(newDue);
                owned.Title = text.Title;
                headerTitle.Text = text.Title;
                messageTitle.Text = text.Message;
                messageBody.Text = text.Body;
                popupSurface.RequestedTheme = isDark ? ElementTheme.Dark : ElementTheme.Light;
                frostedBackground.RequestedTheme = isDark ? ElementTheme.Dark : ElementTheme.Light;
                UiTypography.Apply(popupSurface, isDark);
                background.Color = ReminderBgColor(isDark, activeAcrylic != null && frostedBackground.SystemBackdrop != null);
                messageBackground.Color = isDark ? Windows.UI.Color.FromArgb(255, 65, 65, 68) : Windows.UI.Color.FromArgb(255, 250, 250, 251);
                textBrush.Color = isDark ? Windows.UI.Color.FromArgb(255, 245, 245, 247) : Windows.UI.Color.FromArgb(255, 28, 28, 30);
                secondaryBrush.Color = isDark ? Windows.UI.Color.FromArgb(255, 172, 172, 180) : Windows.UI.Color.FromArgb(255, 105, 105, 114);
                PositionReminderPopup(popupWindow, popupHandle);
            };
            refreshReminderPopup(due);
            popupWindow.Show(false);
            GlassProfile.Event("reminder-popup-show " + due);
        }
        catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex))
        {
            Debug.WriteLine("提醒弹窗无法显示：" + ex.Message);
            GlassProfile.Event("reminder-popup-error " + ex.GetType().Name);
            if (ReferenceEquals(reminderPopup, popup))
            {
                reminderPopup = null;
                refreshReminderPopup = null;
            }
            try { popup?.Close(); } catch { }
        }
    }

    void PositionReminderPopup(AppWindow popupWindow, IntPtr popupHandle)
    {
        var targetPoint = new Win32Point { X = settings.ReminderX, Y = settings.ReminderY };
        IntPtr targetMonitor = settings.ReminderPosition == "custom"
            ? MonitorFromPoint(targetPoint, 2 /* MONITOR_DEFAULTTONEAREST */)
            : MonitorFromWindow(hwnd, 2);
        if (targetMonitor != IntPtr.Zero && MonitorFromWindow(popupHandle, 2) != targetMonitor)
        {
            // Move to the destination before measuring the popup's effective DPI.
            double initialScale = Math.Max(1, GetDpiForWindow(popupHandle) / 96.0);
            popupWindow.MoveAndResize(GetReminderPopupBounds(initialScale));
        }
        double scale = Math.Max(1, GetDpiForWindow(popupHandle) / 96.0);
        popupWindow.MoveAndResize(GetReminderPopupBounds(scale));
    }
    RectInt32 GetReminderPopupBounds(double scale)
    {
        bool custom = settings.ReminderPosition == "custom";
        var area = custom
            ? DisplayArea.GetFromPoint(new PointInt32(settings.ReminderX, settings.ReminderY), DisplayAreaFallback.Nearest).WorkArea
            : DisplayArea.GetFromWindowId(native.Id, DisplayAreaFallback.Primary).WorkArea;
        var bounds = GetReminderBounds(area, settings.ReminderPosition, settings.ReminderWidth, settings.ReminderHeight, scale);
        if (custom)
        {
            bounds.X = Math.Clamp(settings.ReminderX, area.X, area.X + area.Width - bounds.Width);
            bounds.Y = Math.Clamp(settings.ReminderY, area.Y, area.Y + area.Height - bounds.Height);
        }
        return bounds;
    }
    // Position within the widget monitor's work area, including negative monitor coordinates.
    internal static RectInt32 GetReminderBounds(RectInt32 area, string position, double widthDip, double heightDip, double scale)
    {
        int width = Math.Min(area.Width, (int)Math.Ceiling(widthDip * scale));
        int height = Math.Min(area.Height, (int)Math.Ceiling(heightDip * scale));
        int marginX = Math.Min(20, area.Width - width), marginY = Math.Min(20, area.Height - height);
        int left = area.X + marginX, right = area.X + area.Width - width - marginX;
        int top = area.Y + marginY, bottom = area.Y + area.Height - height - marginY;
        int x = position switch { "top-left" or "center-left" or "bottom-left" => left, "top-right" or "center-right" or "bottom-right" => right, _ => area.X + (area.Width - width) / 2 };
        int y = position switch { "top-left" or "top-center" or "top-right" => top, "bottom-left" or "bottom-center" or "bottom-right" => bottom, _ => area.Y + (area.Height - height) / 2 };
        return new RectInt32(x, y, width, height);
    }

    void CloseReminderPopup()
    {
        if (exiting || disposed)
        {
            var popup = reminderPopup;
            reminderPopup = null;
            refreshReminderPopup = null;
            try { popup?.Close(); } catch { }
            return;
        }
        reminderPopup?.AppWindow.Hide();
    }

    Task StartReminderAnimation()
    {
        if (IsRichPet(EffectivePetId)) return StartPolarReminder(reminderDue);
        reminderPetActive = true;
        petHoverTimer?.Stop();
        petAnimation?.PlayOnce();
        walkTimer.Stop();
        walkTimer.Start();
        return Task.CompletedTask;
    }


    async Task StartPolarReminder(int due)
    {
        if (exiting || disposed || !IsRichPet(EffectivePetId)) return;
        int revision = ++reminderAnimationRevision;
        CancelSlack(true);
        CancelPolarCoinAction(false);
        reminderPetActive = true;
        petHoverTimer?.Stop();
        petAnimation?.Stop();
        petAnimation?.ShowPoster();
        reminderAnimation?.Dispose(); reminderAnimation = null;
        walkTimer.Stop(); walkTimer.Start();
        // Each reminder owns the shared pet image until its display period ends.
        bool water = (due & 1) != 0, walk = (due & 2) != 0;
        if (water && walk)
        {
            var stretch = await PlayPolarPhase(true, revision).ConfigureAwait(false);
            if (stretch == null) return;
            await Task.Delay(stretch.Value).ConfigureAwait(false);
            if (exiting || disposed || revision != reminderAnimationRevision || !IsRichPet(EffectivePetId) || DateTime.Now >= reminderUntil) return;
            await PlayPolarPhase(false, revision).ConfigureAwait(false);
            return;
        }
        await PlayPolarPhase(water, revision).ConfigureAwait(false);
    }

    async Task<TimeSpan?> PlayPolarPhase(bool stretch, int revision)
    {
        string file = stretch ? "polar-bear-stretch.frames.br" : "polar-bear-cup-walk.frames.br";
        try
        {
            var animation = await PetAnimationPlayer.LoadAsync(stretch ? pet : waterPetOverlay, Path.Combine(AppContext.BaseDirectory, "assets", file), petAnimationLoads.Token).ConfigureAwait(false);
            var duration = animation.Duration;
            if (!DispatcherQueue.TryEnqueue(() =>
            {
                if (exiting || disposed || revision != reminderAnimationRevision || EffectivePetId != "polar-bear" || DateTime.Now >= reminderUntil)
                { animation.Dispose(); return; }
                reminderAnimation?.Dispose();
                reminderAnimation = animation;
                animation.ShowPoster();
                if (!stretch) { pet.Opacity = 0; waterPetOverlay.Visibility = Visibility.Visible; UpdateWaterOverlayBounds(); }
                animation.PlayOnce();
                GlassProfile.Event("pet-reminder " + (stretch ? "stretch" : "cup-walk"));
            })) { animation.Dispose(); return null; }
            return duration;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is OverflowException || ex is COMException)
        { Debug.WriteLine("北极熊提醒动画无法载入：" + ex.Message); GlassProfile.Event("pet-reminder-error " + ex.GetType().Name); return null; }
    }

    void UpdateWaterOverlayBounds()
    {
        if (waterPetOverlay.Visibility != Visibility.Visible || disposed || pet.ActualWidth <= 0 || pet.ActualHeight <= 0) return;
        try
        {
            // The idle asset is square, centered within the taller Image. The
            // 4:3 water canvas contains that square in its rightmost 3/4.
            double side = Math.Min(pet.ActualWidth, pet.ActualHeight);
            var origin = pet.TransformToVisual(surface).TransformPoint(new Point((pet.ActualWidth - side) / 2, (pet.ActualHeight - side) / 2));
            double width = side * 4 / 3, left = origin.X + side - width, top = origin.Y;
            if (!double.IsFinite(left) || !double.IsFinite(top)) return;
            if (!double.IsFinite(waterPetOverlay.Width) || Math.Abs(waterPetOverlay.Width - width) > .01) waterPetOverlay.Width = width;
            if (!double.IsFinite(waterPetOverlay.Height) || Math.Abs(waterPetOverlay.Height - side) > .01) waterPetOverlay.Height = side;
            var margin = waterPetOverlay.Margin;
            if (Math.Abs(margin.Left - left) > .01 || Math.Abs(margin.Top - top) > .01)
                waterPetOverlay.Margin = new Thickness(left, top, 0, 0);
        }
        catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex))
        { Debug.WriteLine("喝水动画位置更新失败：" + ex.Message); }
    }

    void EndPolarReminder()
    {
        reminderAnimationRevision++;
        reminderPetActive = false;
        reminderDue = 0;
        var animation = reminderAnimation;
        reminderAnimation = null;
        animation?.Dispose();
        waterPetOverlay.Visibility = Visibility.Collapsed; waterPetOverlay.Source = null; pet.Opacity = 1;
        if (petAnimation != null)
        {
            petAnimation.ResetIdle();
            UpdatePetHoverMonitor();
        }
        else
        {
            LoadPet();
        }
        GlassProfile.Event("pet-reminder-reset");
    }

}
