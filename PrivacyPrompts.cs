using System;
using System.IO;
using System.Threading.Tasks;
using System.Threading;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Windows.Graphics;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace OffWorkWidget.WinUI
{
    public static class PrivacyPrompts
    {
        enum Mode { Unlock, Create, Change, Reset }
        static readonly HashSet<XamlRoot> activeRoots = new HashSet<XamlRoot>();

        const int MaxUnlockAttempts = 5;
        public static async Task<bool> UnlockAsync(XamlRoot root, PrivacyStore store, ElementTheme? theme = null)
        {
            if (!store.HasPassword) return await BeginAsync(root, store, Mode.Create, theme);
            // Five failed tries force the reset flow (new password, salary zeroed).
            if (store.UnlockFailures >= MaxUnlockAttempts)
            {
                await BeginAsync(root, store, Mode.Reset, theme);
                return false;
            }
            return await BeginAsync(root, store, Mode.Unlock, theme);
        }

        public static Task<bool> ChangeAsync(XamlRoot root, PrivacyStore store, ElementTheme? theme = null)
        {
            return BeginAsync(root, store, store.HasPassword ? Mode.Change : Mode.Create, theme);
        }

        public static Task<bool> ResetAsync(XamlRoot root, PrivacyStore store, ElementTheme? theme = null)
        {
            return BeginAsync(root, store, Mode.Reset, theme);
        }

        static async Task<bool> BeginAsync(XamlRoot root, PrivacyStore store, Mode mode, ElementTheme? theme)
        {
            if (root == null) throw new ArgumentNullException(nameof(root));
            if (!activeRoots.Add(root)) return false;
            try { return await ShowAsync(root, store, mode, theme: theme); }
            finally { activeRoots.Remove(root); }
        }

        static async Task<bool> ShowAsync(XamlRoot root, PrivacyStore store, Mode mode, bool allowHost = true, Window? hostedWindow = null, ElementTheme? theme = null)
        {
            if (root == null) throw new ArgumentNullException(nameof(root));
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (allowHost && (root.Size.Width < 340 || root.Size.Height < RequiredHeight(mode)))
                return await ShowHostedAsync(root, store, mode, theme);
            var selectedTheme = ResolveTheme(root, theme);
            bool dark = selectedTheme == ElementTheme.Dark;
            var current = CreatePasswordBox(dark);
            var next = CreatePasswordBox(dark);
            var confirm = CreatePasswordBox(dark);
            bool consentChecked = false;
            var consent = CreateAnimatedCheckBox("确认清除原密码并将薪资归零", dark, checkedState => consentChecked = checkedState);
            var error = new TextBlock
            {
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = DangerBrush(dark),
                Visibility = Visibility.Collapsed
            };

            var panel = new StackPanel
            {
                Spacing = 12,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            string help = mode == Mode.Unlock ? "验证后显示当前请求的金额。" :
                mode == Mode.Reset ? "将清除原密码并归零薪资，无法恢复。" :
                mode == Mode.Change ? "输入原密码后修改，薪资将保留。" :
                "请设置 4–20 位密码，重新显示金额时需验证。";
            var description = new TextBlock
            {
                Text = help,
                FontSize = 12.5,
                LineHeight = 18,
                Foreground = mode == Mode.Reset ? DangerBrush(dark) : SubInkBrush(dark),
                TextWrapping = TextWrapping.Wrap
            };
            panel.Children.Add(description);

            bool resetRequested = false;
            bool submitting = false, closed = false, canceled = false;
            var cancellation = new CancellationTokenSource();
            var cancelToken = cancellation.Token;
            void CancelPrompt()
            {
                canceled = true;
                try { cancellation.Cancel(); } catch (ObjectDisposedException) { }
            }

            var form = new ScrollViewer
            {
                Content = panel,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollMode = ScrollMode.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            var formHost = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
            formHost.Children.Add(form);
            WinUI.InputFocusShadow.InstallBlankClickBlur(formHost);

            var dialog = new ContentDialog
            {
                XamlRoot = root,
                RequestedTheme = selectedTheme,
                FontFamily = AppTypography.Ui,
                Background = SurfaceBrush(dark),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(14),
                Title = mode == Mode.Unlock ? "验证密码" : mode == Mode.Create ? "设置金额密码" :
                    mode == Mode.Change ? "修改金额密码" : "忘记密码 · 重置",
                Content = formHost,
                PrimaryButtonText = mode == Mode.Unlock ? "验证并显示" : mode == Mode.Reset ? "归零并重设" : "保存密码",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.None
            };

            Button? forgotButton = null;
            if (mode == Mode.Unlock || mode == Mode.Change)
            {
                forgotButton = CreateLinkButton("忘记密码？", dark);
                forgotButton.Click += (_, _) => { if (submitting) return; resetRequested = true; dialog.Hide(); };
            }

            if (mode == Mode.Unlock || mode == Mode.Change)
                AddPassword(panel, mode == Mode.Unlock ? "金额密码" : "原密码", current, dark, forgotButton);
            if (mode != Mode.Unlock)
            {
                AddPassword(panel, "新密码 · 4–20 位", next, dark);
                AddPassword(panel, "再次输入新密码", confirm, dark);
            }
            if (mode == Mode.Reset) panel.Children.Add(consent);
            panel.Children.Add(error);

            StyleDialog(dialog, dark, hostedWindow != null, mode == Mode.Reset);
            WinUI.UiTypography.Apply(dialog, dark);
            bool succeeded = false;
            Button? primaryBtnRef = null;
            void HandleEnter(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
            {
                if (e.Key != Windows.System.VirtualKey.Enter || submitting || primaryBtnRef == null) return;
                e.Handled = true;
                var peer = new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(primaryBtnRef);
                (peer.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke) as Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)?.Invoke();
            }
            current.KeyDown += HandleEnter;
            next.KeyDown += HandleEnter;
            confirm.KeyDown += HandleEnter;
            dialog.Opened += delegate
            {
                primaryBtnRef = System.Linq.Enumerable.FirstOrDefault(Descendants(dialog), e => e is Button b && b.Name == "PrimaryButton") as Button;
                (mode == Mode.Unlock || mode == Mode.Change ? current : next).Focus(FocusState.Programmatic);
                if (hostedWindow != null) FitHostedDialog(hostedWindow, root, dialog, panel);
            };
            var hostAppWindow = hostedWindow?.AppWindow;
            Windows.Foundation.TypedEventHandler<ContentDialog, ContentDialogClosingEventArgs> closing = (_, _) => { WinUI.GlassProfile.Event("privacy-closing"); if (!succeeded) CancelPrompt(); };
            Windows.Foundation.TypedEventHandler<ContentDialog, ContentDialogClosedEventArgs> dialogClosed = (_, _) => { WinUI.GlassProfile.Event("privacy-closed"); closed = true; CancelPrompt(); };
            Windows.Foundation.TypedEventHandler<AppWindow, AppWindowClosingEventArgs> hostClosing = (_, _) => CancelPrompt();
            dialog.Closing += closing;
            dialog.Closed += dialogClosed;
            if (hostAppWindow != null) hostAppWindow.Closing += hostClosing;
            dialog.PrimaryButtonClick += async (ContentDialog sender, ContentDialogButtonClickEventArgs args) =>
            {
                if (submitting || canceled || closed) { args.Cancel = true; return; }
                var deferral = args.GetDeferral();
                WinUI.GlassProfile.Event("privacy-submit");
                submitting = true;
                dialog.IsPrimaryButtonEnabled = false;
                form.IsEnabled = false;
                try
                {
                    if (mode == Mode.Unlock)
                    {
                        if (!await store.VerifyAsync(current.Password, cancelToken))
                        {
                            int failures = store.UnlockFailures;
                            if (failures >= MaxUnlockAttempts)
                            {
                                // Five failures lock the amount and wipe the stored
                                // salary; only a password reset can re-enable it.
                                try { await store.WriteAsync(w => w.SaveSalary(0), PrivacyStore.Changes.None); }
                                catch (Exception saveEx) when (WinUI.FeatureFaultBoundary.IsRecoverable(saveEx)) { }
                                resetRequested = true;
                                if (!closed) dialog.Hide();
                                return;
                            }
                            throw new ArgumentException($"密码不正确，还可尝试 {MaxUnlockAttempts - failures} 次；连续失败 {MaxUnlockAttempts} 次将要求重置密码并清零薪资。");
                        }
                    }
                    else
                    {
                        PrivacyStore.ValidatePassword(next.Password);
                        if (next.Password != confirm.Password) throw new ArgumentException("两次输入的新密码不一致。");
                        if (mode == Mode.Reset && !consentChecked)
                            throw new ArgumentException("请先确认清除原密码并将薪资归零。");
                        if (mode == Mode.Create) await store.SetInitialPasswordAsync(next.Password, cancelToken);
                        else if (mode == Mode.Change) await store.ChangePasswordAsync(current.Password, next.Password, cancelToken);
                        else await store.ResetPasswordAndSalaryAsync(next.Password, cancelToken);
                    }
                    succeeded = true;
                    WinUI.GlassProfile.Event("privacy-succeeded");
                }
                catch (OperationCanceledException) when (canceled || cancelToken.IsCancellationRequested) { WinUI.GlassProfile.Event("privacy-canceled"); }
                catch (Exception ex)
                {
                    WinUI.GlassProfile.Event("privacy-error-" + ex.GetType().Name);
                    if (closed || canceled) return;
                    args.Cancel = true;
                    error.Text = ex.Message;
                    error.Visibility = Visibility.Visible;
                    if (hostedWindow != null) FitHostedDialog(hostedWindow, root, dialog, panel);
                    current.Password = string.Empty;
                }
                finally
                {
                    submitting = false;
                    if (!closed && !canceled)
                    {
                        try
                        {
                            dialog.IsPrimaryButtonEnabled = true;
                            form.IsEnabled = true;
                            if (args.Cancel) (mode == Mode.Unlock || mode == Mode.Change ? current : next).Focus(FocusState.Programmatic);
                        }
                        catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex)) { }
                    }
                    try { deferral.Complete(); } catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex)) { }
                }
            };
            ContentDialogResult result;
            try { result = await dialog.ShowAsync(); }
            finally
            {
                CancelPrompt();
                dialog.Closing -= closing;
                dialog.Closed -= dialogClosed;
                if (hostAppWindow != null) hostAppWindow.Closing -= hostClosing;
                current.Password = string.Empty;
                next.Password = string.Empty;
                confirm.Password = string.Empty;
                try { cancellation.Dispose(); } catch (ObjectDisposedException) { }
            }
            // Await closure before opening another ContentDialog on the same XamlRoot.
            if (resetRequested)
            {
                if (root.ContentIslandEnvironment == null) return false;
                try
                {
                    if (hostedWindow != null)
                        PositionHost(hostedWindow, root.ContentIslandEnvironment.AppWindowId, Mode.Reset);
                    await ShowAsync(root, store, Mode.Reset, hostedWindow == null, hostedWindow, selectedTheme);
                }
                catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex)) { }
                return false;
            }
            return result == ContentDialogResult.Primary && succeeded;
        }

        static async Task<bool> ShowHostedAsync(XamlRoot source, PrivacyStore store, Mode mode, ElementTheme? requestedTheme)
        {
            var theme = ResolveTheme(source, requestedTheme);
            var host = new Window { Title = "薪资隐私" };
            var content = new Grid
            {
                RequestedTheme = theme,
                Background = SurfaceBrush(theme == ElementTheme.Dark)
            };
            content.Resources.SetResource("ContentDialogSmokeFill", new SolidColorBrush(Colors.Transparent));
            host.Content = content;
            var ownerId = source.ContentIslandEnvironment.AppWindowId;
            var owner = AppWindow.GetFromWindowId(ownerId);
            var ownerHandle = Win32Interop.GetWindowFromWindowId(ownerId);
            host.AppWindow.IsShownInSwitchers = false;
            if (host.AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.IsAlwaysOnTop = (GetWindowLongPtr(ownerHandle, -20).ToInt64() & 8) != 0;
                presenter.SetBorderAndTitleBar(false, false);
                presenter.IsResizable = false;
                presenter.IsMaximizable = false;
                presenter.IsMinimizable = false;
            }
            host.ExtendsContentIntoTitleBar = true;
            host.SetTitleBar(null);
            var hostHandle = WinRT.Interop.WindowNative.GetWindowHandle(host);
            long style = (GetWindowLongPtr(hostHandle, -16).ToInt64() & ~0x00CF0000L) | 0x80000000L;
            SetWindowLongPtr(hostHandle, -16, new IntPtr(style));
            SetWindowPos(hostHandle, IntPtr.Zero, 0, 0, 0, 0, 0x0037);
            int corner = 2, noBorder = -2, noFrame = 1;
            DwmSetWindowAttribute(hostHandle, 2, ref noFrame, 4);
            DwmSetWindowAttribute(hostHandle, 33, ref corner, 4);
            DwmSetWindowAttribute(hostHandle, 34, ref noBorder, 4);
            PositionHost(host, ownerId, mode);
            var loaded = new TaskCompletionSource<bool>();
            content.Loaded += (_, _) => loaded.TrySetResult(true);
            bool closed = false;
            Windows.Foundation.TypedEventHandler<AppWindow, object> ownerDestroying = (_, _) =>
            {
                // Keep WinUI window disposal outside the source window destruction callback.
                content.DispatcherQueue.TryEnqueue(() =>
                {
                    if (content.XamlRoot is XamlRoot hostRoot)
                        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(hostRoot))
                            HideDialogs(popup.Child);
                    if (!closed) host.Close();
                });
            };
            owner.Destroying += ownerDestroying;
            host.AppWindow.Closing += (_, _) =>
            {
                if (content.XamlRoot is XamlRoot hostRoot)
                    foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(hostRoot))
                        HideDialogs(popup.Child);
            };
            host.Closed += (_, _) =>
            {
                closed = true;
                loaded.TrySetResult(false);
                if (content.XamlRoot is XamlRoot hostRoot)
                    foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(hostRoot))
                        HideDialogs(popup.Child);
            };
            bool ownerEnabled = IsWindowEnabled(ownerHandle);
            if (ownerEnabled) EnableWindow(ownerHandle, false);
            try
            {
                host.Activate();
                if (!await loaded.Task) return false;
                return await ShowAsync(content.XamlRoot, store, mode, false, host, theme);
            }
            finally
            {
                try { owner.Destroying -= ownerDestroying; } catch { }
                try { if (ownerEnabled) EnableWindow(ownerHandle, true); } catch { }
                try { if (!closed) host.Close(); } catch { }
            }
        }

        static void PositionHost(Window host, WindowId ownerId, Mode mode)
        {
            var owner = AppWindow.GetFromWindowId(ownerId);
            double scale = Math.Max(1, GetDpiForWindow(Win32Interop.GetWindowFromWindowId(ownerId)) / 96.0);
            var area = DisplayArea.GetFromWindowId(ownerId, DisplayAreaFallback.Nearest).WorkArea;
            int width = Math.Min(area.Width, (int)Math.Ceiling(344 * scale));
            int height = Math.Min(area.Height, (int)Math.Ceiling((RequiredHeight(mode) + 12) * scale));
            int x = Math.Clamp(owner.Position.X + (owner.Size.Width - width) / 2, area.X, area.X + area.Width - width);
            int y = Math.Clamp(owner.Position.Y + (owner.Size.Height - height) / 2, area.Y, area.Y + area.Height - height);
            host.AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
        }

        static void HideDialogs(DependencyObject element)
        {
            if (element is ContentDialog dialog) { dialog.Hide(); return; }
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
                HideDialogs(VisualTreeHelper.GetChild(element, i));
        }

        static double RequiredHeight(Mode mode) => mode == Mode.Unlock ? 264 : mode == Mode.Create ? 326 : mode == Mode.Change ? 416 : 362;

        [DllImport("user32.dll")]
        static extern bool EnableWindow(IntPtr window, bool enabled);
        [DllImport("user32.dll")]
        static extern bool IsWindowEnabled(IntPtr window);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
        [DllImport("user32.dll")]
        static extern uint GetDpiForWindow(IntPtr window);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

        static ElementTheme ResolveTheme(XamlRoot root, ElementTheme? requested)
        {
            if (requested is ElementTheme.Dark or ElementTheme.Light) return requested.Value;
            if (root?.Content is FrameworkElement fe && fe.ActualTheme is ElementTheme.Dark or ElementTheme.Light) return fe.ActualTheme;
            return ElementTheme.Light;
        }

        static void FitHostedDialog(Window host, XamlRoot root, ContentDialog dialog, StackPanel panel)
        {
            host.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                try
                {
                    if (panel.XamlRoot == null) return;
                    dialog.UpdateLayout();
                    var title = System.Linq.Enumerable.FirstOrDefault(Descendants(dialog), e => e is ContentControl c && c.Name == "Title") as FrameworkElement;
                    var command = System.Linq.Enumerable.FirstOrDefault(Descendants(dialog), e => e is Grid g && g.Name == "CommandSpace") as FrameworkElement;
                    if (title == null || command == null) return;
                    double measureWidth = Math.Max(220, root.Size.Width - 40);
                    panel.Measure(new Windows.Foundation.Size(measureWidth, double.PositiveInfinity));
                    double dpi = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(host)) / 96d;
                    int inset = Math.Max(0, host.AppWindow.Size.Height - (int)Math.Round(root.Size.Height * dpi));
                    int height = (int)Math.Ceiling((panel.DesiredSize.Height + title.ActualHeight + 12 + 36 + command.ActualHeight + 20) * dpi) + inset;
                    var area = DisplayArea.GetFromWindowId(host.AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
                    height = Math.Min(height, area.Height);
                    int y = Math.Clamp(host.AppWindow.Position.Y + (host.AppWindow.Size.Height - height) / 2, area.Y, area.Y + area.Height - height);
                    host.AppWindow.MoveAndResize(new RectInt32(host.AppWindow.Position.X, y, host.AppWindow.Size.Width, height));
                }
                catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex)) { }
            });
        }

        static SolidColorBrush SurfaceBrush(bool dark) => new SolidColorBrush(dark ? ColorHelper.FromArgb(255, 37, 38, 43) : Colors.White);
        static SolidColorBrush InkBrush(bool dark) => new SolidColorBrush(dark ? ColorHelper.FromArgb(255, 242, 242, 247) : ColorHelper.FromArgb(255, 28, 28, 30));
        static SolidColorBrush SubInkBrush(bool dark) => new SolidColorBrush(dark ? ColorHelper.FromArgb(255, 174, 174, 182) : ColorHelper.FromArgb(255, 107, 107, 116));
        static SolidColorBrush AccentBrush(bool dark) => new SolidColorBrush(dark ? ColorHelper.FromArgb(255, 10, 132, 255) : ColorHelper.FromArgb(255, 0, 122, 255));
        static SolidColorBrush DangerBrush(bool dark) => new SolidColorBrush(dark ? ColorHelper.FromArgb(255, 255, 105, 97) : ColorHelper.FromArgb(255, 217, 48, 37));
        static SolidColorBrush FieldBrush(bool dark) => new SolidColorBrush(dark ? ColorHelper.FromArgb(255, 50, 52, 59) : ColorHelper.FromArgb(255, 243, 244, 247));
        static SolidColorBrush FieldFocusBrush(bool dark) => new SolidColorBrush(dark ? ColorHelper.FromArgb(255, 58, 60, 68) : Colors.White);
        static SolidColorBrush SecondaryButtonBrush(bool dark) => new SolidColorBrush(dark ? ColorHelper.FromArgb(255, 58, 60, 68) : ColorHelper.FromArgb(255, 236, 238, 242));
        static SolidColorBrush SecondaryButtonHoverBrush(bool dark) => new SolidColorBrush(dark ? ColorHelper.FromArgb(255, 69, 72, 82) : ColorHelper.FromArgb(255, 226, 229, 235));
        static SolidColorBrush SecondaryButtonPressedBrush(bool dark) => new SolidColorBrush(dark ? ColorHelper.FromArgb(255, 80, 83, 94) : ColorHelper.FromArgb(255, 216, 220, 228));

        static Button CreateAnimatedCheckBox(string text, bool dark, Action<bool> onChanged)
        {
            bool isChecked = false;
            var transparent = new SolidColorBrush(Colors.Transparent);
            var idleBorder = new SolidColorBrush(dark ? ColorHelper.FromArgb(255, 92, 95, 106) : ColorHelper.FromArgb(255, 194, 198, 208));
            var checkedFill = new SolidColorBrush(dark ? ColorHelper.FromArgb(255, 255, 69, 58) : ColorHelper.FromArgb(255, 229, 57, 53));
            var boxScale = new ScaleTransform { ScaleX = 1, ScaleY = 1 };

            var fillLayer = new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(5.5),
                Background = checkedFill,
                Opacity = 0,
                IsHitTestVisible = false
            };

            var checkGeom = new PathGeometry();
            var fig = new PathFigure { StartPoint = new Windows.Foundation.Point(4.0, 9.2), IsClosed = false };
            fig.Segments.Add(new LineSegment { Point = new Windows.Foundation.Point(7.4, 12.6) });
            fig.Segments.Add(new LineSegment { Point = new Windows.Foundation.Point(14.0, 5.6) });
            checkGeom.Figures.Add(fig);

            var checkPath = new Microsoft.UI.Xaml.Shapes.Path
            {
                Data = checkGeom,
                Stroke = new SolidColorBrush(Colors.White),
                StrokeThickness = 2.0,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeDashArray = new DoubleCollection { 16, 16 },
                StrokeDashOffset = 16,
                Opacity = 0,
                IsHitTestVisible = false
            };

            var boxBorder = new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(5.5),
                BorderThickness = new Thickness(1.5),
                BorderBrush = idleBorder,
                Background = transparent,
                IsHitTestVisible = false
            };
            var boxGrid = new Grid
            {
                Width = 18,
                Height = 18,
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
                RenderTransform = boxScale,
                VerticalAlignment = VerticalAlignment.Center
            };
            boxGrid.Children.Add(boxBorder);
            boxGrid.Children.Add(fillLayer);
            boxGrid.Children.Add(checkPath);

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 9,
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(boxGrid);
            row.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = 12.5,
                Foreground = InkBrush(dark),
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            });

            var btn = new Button
            {
                Content = row,
                Background = transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0, 4, 4, 4),
                MinWidth = 0,
                MinHeight = 28,
                Margin = new Thickness(0, 2, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(6)
            };
            AutomationProperties.SetName(btn, text);
            foreach (string state in new[] { "", "PointerOver", "Pressed" })
            {
                btn.Resources.SetResource("ButtonBackground" + state, transparent);
                btn.Resources.SetResource("ButtonBorderBrush" + state, transparent);
            }

            Storyboard? activeAnim = null;
            btn.Click += (_, _) =>
            {
                isChecked = !isChecked;
                onChanged(isChecked);
                activeAnim?.Stop();
                boxBorder.BorderBrush = isChecked ? checkedFill : idleBorder;

                var sb = new Storyboard();
                var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };

                var fillAnim = new DoubleAnimation
                {
                    To = isChecked ? 1.0 : 0.0,
                    Duration = new Duration(TimeSpan.FromMilliseconds(isChecked ? 150 : 120)),
                    EasingFunction = easeOut
                };
                Storyboard.SetTarget(fillAnim, fillLayer);
                Storyboard.SetTargetProperty(fillAnim, "Opacity");
                sb.Children.Add(fillAnim);

                var pathOpacity = new DoubleAnimation
                {
                    To = isChecked ? 1.0 : 0.0,
                    Duration = new Duration(TimeSpan.FromMilliseconds(isChecked ? 120 : 90))
                };
                Storyboard.SetTarget(pathOpacity, checkPath);
                Storyboard.SetTargetProperty(pathOpacity, "Opacity");
                sb.Children.Add(pathOpacity);

                var dashAnim = new DoubleAnimation
                {
                    From = isChecked ? 16.0 : checkPath.StrokeDashOffset,
                    To = isChecked ? 0.0 : 16.0,
                    BeginTime = isChecked ? TimeSpan.FromMilliseconds(55) : TimeSpan.Zero,
                    Duration = new Duration(TimeSpan.FromMilliseconds(isChecked ? 210 : 120)),
                    EasingFunction = easeOut,
                    EnableDependentAnimation = true
                };
                Storyboard.SetTarget(dashAnim, checkPath);
                Storyboard.SetTargetProperty(dashAnim, "StrokeDashOffset");
                sb.Children.Add(dashAnim);

                foreach (string prop in new[] { "ScaleX", "ScaleY" })
                {
                    var pop = new DoubleAnimationUsingKeyFrames();
                    if (isChecked)
                    {
                        pop.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(0), Value = 1.0 });
                        pop.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(75), Value = 0.85, EasingFunction = easeOut });
                        pop.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(165), Value = 1.10, EasingFunction = easeOut });
                        pop.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(245), Value = 1.0, EasingFunction = easeOut });
                    }
                    else
                    {
                        pop.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(0), Value = 1.0 });
                        pop.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(80), Value = 0.92, EasingFunction = easeOut });
                        pop.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(170), Value = 1.0, EasingFunction = easeOut });
                    }
                    Storyboard.SetTarget(pop, boxScale);
                    Storyboard.SetTargetProperty(pop, prop);
                    sb.Children.Add(pop);
                }

                activeAnim = sb;
                sb.Begin();
            };
            return btn;
        }

        static Button CreateLinkButton(string text, bool dark)
        {
            var transparent = new SolidColorBrush(Colors.Transparent);
            var accent = AccentBrush(dark);
            var hoverBg = new SolidColorBrush(dark ? ColorHelper.FromArgb(30, 10, 132, 255) : ColorHelper.FromArgb(20, 0, 122, 255));
            var pressedBg = new SolidColorBrush(dark ? ColorHelper.FromArgb(48, 10, 132, 255) : ColorHelper.FromArgb(36, 0, 122, 255));
            var btn = new Button
            {
                Content = text,
                FontSize = 12.5,
                Foreground = accent,
                Background = transparent,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 2, 6, 2),
                MinWidth = 0,
                MinHeight = 0,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            btn.Resources.SetResource("ButtonBackground", transparent);
            btn.Resources.SetResource("ButtonBackgroundPointerOver", hoverBg);
            btn.Resources.SetResource("ButtonBackgroundPressed", pressedBg);
            btn.Resources.SetResource("ButtonForeground", accent);
            btn.Resources.SetResource("ButtonForegroundPointerOver", accent);
            btn.Resources.SetResource("ButtonForegroundPressed", accent);
            btn.Resources.SetResource("ButtonBorderBrush", transparent);
            btn.Resources.SetResource("ButtonBorderBrushPointerOver", transparent);
            btn.Resources.SetResource("ButtonBorderBrushPressed", transparent);
            return btn;
        }

        static void StyleDialog(ContentDialog dialog, bool dark, bool hosted, bool destructive)
        {
            var transparent = new SolidColorBrush(Colors.Transparent);
            dialog.Resources.SetResource("ContentDialogMinWidth", hosted ? 320d : 316d);
            dialog.Resources.SetResource("ContentDialogMaxWidth", 356d);
            dialog.Resources.SetResource("ContentDialogPadding", new Thickness(20, 18, 20, 18));
            dialog.Resources.SetResource("ContentDialogTitleMargin", new Thickness(0, 0, 0, 6));
            dialog.Resources.SetResource("ContentDialogTopOverlay", transparent);
            dialog.Resources.SetResource("ContentDialogSeparatorThickness", new Thickness(0));
            dialog.Resources.SetResource("ContentDialogBorderWidth", new Thickness(0));
            dialog.Resources.SetResource("ContentDialogBorderBrush", transparent);
            if (hosted)
            {
                dialog.CornerRadius = new CornerRadius(0);
                dialog.Resources.SetResource("ContentDialogSmokeFill", transparent);
                dialog.Resources.SetResource("ContentDialogLightDismissOverlayBackground", transparent);
            }

            var primaryBg = destructive
                ? new SolidColorBrush(dark ? ColorHelper.FromArgb(255, 255, 69, 58) : ColorHelper.FromArgb(255, 229, 57, 53))
                : new SolidColorBrush(dark ? ColorHelper.FromArgb(255, 10, 132, 255) : ColorHelper.FromArgb(255, 0, 122, 255));
            var primaryHover = destructive
                ? new SolidColorBrush(dark ? ColorHelper.FromArgb(255, 255, 92, 82) : ColorHelper.FromArgb(255, 211, 47, 47))
                : new SolidColorBrush(dark ? ColorHelper.FromArgb(255, 41, 151, 255) : ColorHelper.FromArgb(255, 0, 110, 235));
            var primaryPressed = destructive
                ? new SolidColorBrush(dark ? ColorHelper.FromArgb(255, 224, 58, 48) : ColorHelper.FromArgb(255, 198, 40, 40))
                : new SolidColorBrush(dark ? ColorHelper.FromArgb(255, 0, 113, 227) : ColorHelper.FromArgb(255, 0, 96, 210));

            dialog.Resources.SetResource("AccentButtonBackground", primaryBg);
            dialog.Resources.SetResource("AccentButtonBackgroundPointerOver", primaryHover);
            dialog.Resources.SetResource("AccentButtonBackgroundPressed", primaryPressed);

            dialog.Resources.SetResource("ButtonBackground", SecondaryButtonBrush(dark));
            dialog.Resources.SetResource("ButtonBackgroundPointerOver", SecondaryButtonHoverBrush(dark));
            dialog.Resources.SetResource("ButtonBackgroundPressed", SecondaryButtonPressedBrush(dark));
            var secondaryFg = InkBrush(dark);
            foreach (string state in new[] { "", "PointerOver", "Pressed" })
            {
                dialog.Resources.SetResource("AccentButtonForeground" + state, new SolidColorBrush(Colors.White));
                dialog.Resources.SetResource("AccentButtonBorderBrush" + state, transparent);
                dialog.Resources.SetResource("ButtonForeground" + state, secondaryFg);
                dialog.Resources.SetResource("ButtonBorderBrush" + state, transparent);
            }

            var primaryStyle = ActionStyle(dark, true, primaryBg);
            var closeStyle = ActionStyle(dark, false, SecondaryButtonBrush(dark));
            dialog.Resources.SetResource("AccentButtonStyle", primaryStyle);
            dialog.PrimaryButtonStyle = primaryStyle;
            dialog.CloseButtonStyle = closeStyle;
            dialog.Opened += (_, _) =>
            {
                foreach (var element in Descendants(dialog))
                {
                    if (element is ContentControl title && title.Name == "Title")
                    {
                        title.FontFamily = AppTypography.Ui;
                        title.FontSize = 18;
                        title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                    }
                    if (element is Button actionBtn && (actionBtn.Name == "PrimaryButton" || actionBtn.Name == "CloseButton"))
                    {
                        bool isPrimary = actionBtn.Name == "PrimaryButton";
                        actionBtn.Height = 38;
                        actionBtn.MinHeight = 38;
                        actionBtn.CornerRadius = new CornerRadius(10);
                        actionBtn.FontFamily = AppTypography.Ui;
                        actionBtn.FontSize = 14;
                        actionBtn.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                        actionBtn.Padding = new Thickness(12, 0, 12, 0);
                        actionBtn.BorderThickness = new Thickness(0);
                        var fg = isPrimary ? new SolidColorBrush(Colors.White) : InkBrush(dark);
                        actionBtn.Background = isPrimary ? primaryBg : SecondaryButtonBrush(dark);
                        actionBtn.Foreground = fg;
                        actionBtn.Resources.SetResource("ButtonBackground", isPrimary ? primaryBg : SecondaryButtonBrush(dark));
                        actionBtn.Resources.SetResource("ButtonBackgroundPointerOver", isPrimary ? primaryHover : SecondaryButtonHoverBrush(dark));
                        actionBtn.Resources.SetResource("ButtonBackgroundPressed", isPrimary ? primaryPressed : SecondaryButtonPressedBrush(dark));
                        actionBtn.Resources.SetResource("ButtonForeground", fg);
                        actionBtn.Resources.SetResource("ButtonForegroundPointerOver", fg);
                        actionBtn.Resources.SetResource("ButtonForegroundPressed", fg);
                        actionBtn.Resources.SetResource("ButtonBorderBrush", transparent);
                        actionBtn.Resources.SetResource("ButtonBorderBrushPointerOver", transparent);
                        actionBtn.Resources.SetResource("ButtonBorderBrushPressed", transparent);
                    }
                    if (element is Grid command && command.Name == "CommandSpace")
                    {
                        command.Padding = new Thickness(20, 4, 20, 18);
                        command.Background = transparent;
                    }
                    if (hosted && element is Border body && body.Name == "BackgroundElement")
                    {
                        body.Margin = new Thickness(0); body.CornerRadius = new CornerRadius(0);
                        body.HorizontalAlignment = HorizontalAlignment.Stretch; body.VerticalAlignment = VerticalAlignment.Stretch;
                    }
                }
            };
        }

        static Style ActionStyle(bool dark, bool primary, SolidColorBrush background)
        {
            var style = new Style(typeof(Button));
            style.Setters.Add(new Setter(Control.MinWidthProperty, 0d));
            style.Setters.Add(new Setter(FrameworkElement.HeightProperty, 38d));
            style.Setters.Add(new Setter(Control.MinHeightProperty, 38d));
            style.Setters.Add(new Setter(Control.FontFamilyProperty, AppTypography.Ui));
            style.Setters.Add(new Setter(Control.FontSizeProperty, 14d));
            style.Setters.Add(new Setter(Control.FontWeightProperty, Microsoft.UI.Text.FontWeights.SemiBold));
            style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(10)));
            style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(12, 0, 12, 0)));
            style.Setters.Add(new Setter(Control.BackgroundProperty, background));
            style.Setters.Add(new Setter(Control.ForegroundProperty, primary ? new SolidColorBrush(Colors.White) : InkBrush(dark)));
            return style;
        }

        static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                yield return child;
                foreach (var item in Descendants(child)) yield return item;
            }
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        static PasswordBox CreatePasswordBox(bool dark)
        {
            var fieldBg = FieldBrush(dark);
            var focusBg = FieldFocusBrush(dark);
            var transparent = new SolidColorBrush(Colors.Transparent);
            var input = new PasswordBox
            {
                MaxLength = 20,
                FontSize = 13.5,
                MinHeight = 38,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(9),
                Background = fieldBg,
                Foreground = InkBrush(dark),
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(11, 7, 11, 7)
            };
            foreach (string state in new[] { "", "PointerOver", "Focused", "Disabled" })
            {
                input.Resources.SetResource("TextControlBorderBrush" + state, transparent);
                input.Resources.SetResource("TextControlBackground" + state, state == "Focused" ? focusBg : fieldBg);
            }
            input.Resources.SetResource("TextControlBorderThemeThickness", new Thickness(0));
            input.Resources.SetResource("TextControlBorderThemeThicknessFocused", new Thickness(0));
            input.Loaded += (_, _) => { input.ApplyTemplate(); CenterPasswordContent(input); };
            return input;
        }

        static void CenterPasswordContent(DependencyObject element)
        {
            // The native template does not bind VerticalContentAlignment to its editor.
            if (element is ScrollViewer content && content.Name == "ContentElement")
            {
                content.VerticalAlignment = VerticalAlignment.Center;
                return;
            }
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
                CenterPasswordContent(VisualTreeHelper.GetChild(element, i));
        }

        static void AddPassword(StackPanel panel, string label, PasswordBox input, bool dark, Button? trailingAction = null)
        {
            AutomationProperties.SetName(input, label);
            var field = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Stretch };
            if (trailingAction != null)
            {
                var header = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
                header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                header.Children.Add(new TextBlock
                {
                    Text = label,
                    FontSize = 13,
                    FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                    Foreground = InkBrush(dark),
                    VerticalAlignment = VerticalAlignment.Center
                });
                Grid.SetColumn(trailingAction, 1);
                header.Children.Add(trailingAction);
                field.Children.Add(header);
            }
            else
            {
                field.Children.Add(new TextBlock
                {
                    Text = label,
                    FontSize = 13,
                    FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                    Foreground = InkBrush(dark)
                });
            }
            var wrapped = WinUI.InputFocusShadow.Wrap(input);
            wrapped.HorizontalAlignment = HorizontalAlignment.Stretch;
            field.Children.Add(wrapped);
            panel.Children.Add(field);
        }
    }
}
