using System;
using System.Collections.Generic;
using System.Globalization;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;

namespace OffWorkWidget.WinUI
{
    public sealed partial class SettingsWindow
    {
        Border BuildIdleTextRow()
        {
            var card = new Border();
            var panel = new StackPanel { Spacing = 0 };
            var header = new Grid { ColumnSpacing = 12 };
            header.ColumnDefinitions.Add(new ColumnDefinition());
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var labels = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            labels.Children.Add(new TextBlock
            {
                Text = "息屏淡隐", FontSize = 14, Foreground = inkBrush, TextWrapping = TextWrapping.Wrap
            });
            var summaryText = new TextBlock { FontSize = 12, Foreground = subInkBrush, TextTrimming = TextTrimming.CharacterEllipsis };
            labels.Children.Add(summaryText);
            Grid.SetColumn(labels, 0); header.Children.Add(labels);

            var dimSwitch = CreateGreenSwitch(idleTextDimEnabled);
            dimSwitch.VerticalAlignment = VerticalAlignment.Center;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(dimSwitch, "启用息屏文字淡隐");
            Grid.SetColumn(dimSwitch, 1); header.Children.Add(dimSwitch);
            panel.Children.Add(header);

            // Unified 3-way segmented mode selector ([ 移开淡隐 | 纯享摆件 | 极简专注 ]) with GPU sliding thumb
            var idleInnerStack = new StackPanel { Spacing = 0, Padding = new Thickness(12, 10, 12, 10) };
            var modeTransparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            var modeCapsule = new Border
            {
                CornerRadius = new CornerRadius(9), Padding = new Thickness(2),
                Background = inputBackgroundBrush, BorderBrush = dividerBrush, BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            var modeGrid = new Grid { ColumnSpacing = 2 };
            modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var modeThumbSlide = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(125) };
            var modeThumb = new Border
            {
                CornerRadius = new CornerRadius(7),
                Background = restPresetSelectionBrush,
                BorderBrush = restPresetBorderBrush,
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Left,
                IsHitTestVisible = false
            };
            Grid.SetColumn(modeThumb, 0);
            Grid.SetColumnSpan(modeThumb, 3);
            modeGrid.Children.Add(modeThumb);
            (Button Btn, TextBlock Label) MakeModeItem(string text)
            {
                var lbl = new TextBlock
                {
                    Text = text, FontSize = 11.5, FontWeight = Microsoft.UI.Text.FontWeights.Normal,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    TextWrapping = TextWrapping.NoWrap, IsTextScaleFactorEnabled = false
                };
                var btn = new Button
                {
                    Content = lbl, Padding = new Thickness(6, 4.5, 6, 4.5), MinHeight = 0, MinWidth = 0,
                    Background = modeTransparent, BorderThickness = new Thickness(0),
                    CornerRadius = new CornerRadius(7), HorizontalAlignment = HorizontalAlignment.Stretch,
                    UseSystemFocusVisuals = false
                };
                btn.Resources.SetResource("ButtonBackgroundPointerOver", modeTransparent);
                btn.Resources.SetResource("ButtonBackgroundPressed", modeTransparent);
                return (btn, lbl);
            }
            var modeDim = MakeModeItem("移开淡隐");
            var modeHide = MakeModeItem("纯享摆件");
            var modeMinimal = MakeModeItem("极简专注");
            Grid.SetColumn(modeDim.Btn, 0); modeGrid.Children.Add(modeDim.Btn);
            Grid.SetColumn(modeHide.Btn, 1); modeGrid.Children.Add(modeHide.Btn);
            Grid.SetColumn(modeMinimal.Btn, 2); modeGrid.Children.Add(modeMinimal.Btn);
            var modeHost = new Grid();
            var modeInput = new Grid
            {
                Background = modeTransparent,
                ManipulationMode = ManipulationModes.None
            };
            modeHost.Children.Add(modeGrid);
            modeHost.Children.Add(modeInput);
            int GetIdleModeIndex() => hideAllText ? 1 : (idleMinimalMode ? 2 : 0);
            void SyncModeThumb(bool animate)
            {
                double w0 = modeDim.Btn.ActualWidth;
                double w1 = modeHide.Btn.ActualWidth;
                double w2 = modeMinimal.Btn.ActualWidth;
                if (w0 <= 1 || w1 <= 1 || w2 <= 1) return;
                int idx = GetIdleModeIndex();
                modeThumb.Width = idx == 0 ? w0 : (idx == 1 ? w1 : w2);
                modeThumb.TranslationTransition = animate && animationSettings.AnimationsEnabled ? modeThumbSlide : null;
                float tx = idx == 0 ? 0f : (idx == 1 ? (float)(w0 + 2.0) : (float)(w0 + w1 + 4.0));
                modeThumb.Translation = new System.Numerics.Vector3(tx, 0f, 0f);
            }
            modeDim.Btn.SizeChanged += (_, __) => SyncModeThumb(animate: false);
            modeHide.Btn.SizeChanged += (_, __) => SyncModeThumb(animate: false);
            modeMinimal.Btn.SizeChanged += (_, __) => SyncModeThumb(animate: false);
            modeCapsule.Child = modeHost;
            idleInnerStack.Children.Add(modeCapsule);

            var controlRow = new Grid { ColumnSpacing = 10, Margin = new Thickness(0, 8, 0, 0) };
            controlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            controlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var controlRevealHost = new Border
            {
                Child = controlRow,
                Visibility = hideAllText ? Visibility.Collapsed : Visibility.Visible,
                Opacity = hideAllText ? 0 : 1,
                IsHitTestVisible = !hideAllText
            };
            var ctrlRevealClip = new RectangleGeometry();
            var ctrlRevealClock = new Stopwatch();
            bool ctrlShown = !hideAllText, ctrlAnimating = false;
            double ctrlH = 0, ctrlFrom = 0, ctrlTarget = 0, ctrlOpFrom = 0;
            void FinishCtrlReveal()
            {
                CompositionTarget.Rendering -= AnimateCtrlReveal;
                ctrlRevealClock.Stop(); ctrlAnimating = false; ctrlH = ctrlTarget;
                controlRevealHost.Height = double.NaN; controlRevealHost.Clip = null;
                controlRevealHost.Visibility = ctrlShown ? Visibility.Visible : Visibility.Collapsed;
                controlRevealHost.Opacity = ctrlShown ? 1 : 0;
                controlRevealHost.IsHitTestVisible = ctrlShown;
            }
            void AnimateCtrlReveal(object? sender, object args)
            {
                if (windowClosed) { FinishCtrlReveal(); return; }
                double p = animationSettings.AnimationsEnabled ? Math.Clamp(ctrlRevealClock.Elapsed.TotalMilliseconds / 130.0, 0, 1) : 1;
                double eased = p * p * (3.0 - 2.0 * p);
                ctrlH = ctrlFrom + (ctrlTarget - ctrlFrom) * eased;
                controlRevealHost.Height = Math.Max(0, ctrlH);
                controlRevealHost.Opacity = ctrlOpFrom + ((ctrlShown ? 1.0 : 0.0) - ctrlOpFrom) * eased;
                ctrlRevealClip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, idleInnerStack.ActualWidth), Math.Max(0, ctrlH));
                controlRevealHost.Clip = ctrlRevealClip;
                if (p >= 1) FinishCtrlReveal();
            }
            void SetCtrlReveal(bool show)
            {
                if (ctrlShown == show && !ctrlAnimating) return;
                ctrlShown = show;
                ctrlFrom = ctrlAnimating ? ctrlH : (controlRevealHost.Visibility == Visibility.Collapsed ? 0 : controlRevealHost.ActualHeight);
                ctrlOpFrom = controlRevealHost.Visibility == Visibility.Collapsed ? 0 : controlRevealHost.Opacity;
                controlRevealHost.IsHitTestVisible = show;
                if (show)
                {
                    controlRevealHost.Visibility = Visibility.Visible;
                    controlRevealHost.Height = double.NaN;
                    controlRow.Measure(new Windows.Foundation.Size(Math.Max(1, idleInnerStack.ActualWidth), double.PositiveInfinity));
                    ctrlTarget = Math.Max(34.0, controlRow.DesiredSize.Height);
                }
                else
                {
                    ctrlTarget = 0;
                }
                if (!root.IsLoaded || !animationSettings.AnimationsEnabled) { FinishCtrlReveal(); return; }
                controlRevealHost.Visibility = Visibility.Visible;
                ctrlRevealClock.Restart();
                if (!ctrlAnimating) { ctrlAnimating = true; CompositionTarget.Rendering += AnimateCtrlReveal; }
                AnimateCtrlReveal(null, null!);
            }
            Closed += (_, __) => { CompositionTarget.Rendering -= AnimateCtrlReveal; ctrlRevealClock.Stop(); };

            var pillTrack = new Grid
            {
                Height = 26, CornerRadius = new CornerRadius(13),
                Background = inputBackgroundBrush,
                BorderBrush = restPresetBorderBrush,
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center
            };
            var fillBar = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Stretch,
                CornerRadius = new CornerRadius(12),
                Background = timeHoverBrush,
                IsHitTestVisible = false
            };
            var pillClip = new RectangleGeometry();
            pillTrack.Clip = pillClip;
            var iconOverlay = new Grid { Padding = new Thickness(9, 0, 9, 0), IsHitTestVisible = false };
            iconOverlay.Children.Add(new FontIcon
            {
                Glyph = "\uE708", FontSize = 11, Foreground = inkBrush, Opacity = 0.55,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center
            });
            iconOverlay.Children.Add(new FontIcon
            {
                Glyph = "\uE706", FontSize = 11, Foreground = inkBrush, Opacity = 0.55,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
            });
            pillTrack.Children.Add(fillBar);
            pillTrack.Children.Add(iconOverlay);

            var transparentBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            bool editingReadout = false;
            var readoutBox = new TextBox
            {
                TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch, Height = 26, MinHeight = 0, MinWidth = 0,
                Padding = new Thickness(4, 1, 4, 1), BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(13), Background = transparentBrush,
                FontSize = 12, FontFamily = AppTypography.Numeric, FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                Foreground = inkBrush, SelectionHighlightColor = accentBlue, SelectionHighlightColorWhenNotFocused = accentBlue,
                IsSpellCheckEnabled = false, IsTextScaleFactorEnabled = false, UseSystemFocusVisuals = false
            };
            readoutBox.Resources.SetResource("TextControlBackground", transparentBrush);
            readoutBox.Resources.SetResource("TextControlBackgroundPointerOver", timeHoverBrush);
            readoutBox.Resources.SetResource("TextControlBackgroundFocused", selectionBackgroundBrush);
            readoutBox.Resources.SetResource("TextControlBorderBrush", transparentBrush);
            readoutBox.Resources.SetResource("TextControlBorderBrushPointerOver", transparentBrush);
            readoutBox.Resources.SetResource("TextControlBorderBrushFocused", accentBlue);
            readoutBox.Resources.SetResource("TextControlBorderThemeThickness", new Thickness(0));
            readoutBox.Resources.SetResource("TextControlBorderThemeThicknessFocused", new Thickness(1.25));
            readoutBox.Resources.SetResource("TextControlForeground", inkBrush);
            readoutBox.Resources.SetResource("TextControlForegroundPointerOver", inkBrush);
            readoutBox.Resources.SetResource("TextControlForegroundFocused", inkBrush);
            readoutBox.Loaded += (_, __) => HideTextBoxClearButton(readoutBox);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(readoutBox, "息屏文字不透明度百分比");

            var readoutBadge = new Border
            {
                Width = 58, Height = 26, CornerRadius = new CornerRadius(13),
                Background = timeHoverBrush, VerticalAlignment = VerticalAlignment.Center,
                Child = readoutBox
            };

            string FormatIdleLabel(int v) => v == 0 ? "全隐" : $"{v}%";
            void SyncIdleVisuals(bool emitPreview)
            {
                int modeIdx = GetIdleModeIndex();
                bool emptyGlassOrnament = false;
                if (idleTextDimEnabled && modeIdx == 1)
                {
                    int curEffect = 0;
                    try { curEffect = privacy.SelectedEffect; } catch { }
                    emptyGlassOrnament = string.Equals(petId, "none", StringComparison.OrdinalIgnoreCase) && curEffect == 0;
                }
                summaryText.Text = !idleTextDimEnabled
                    ? "移开鼠标保持文字常亮"
                    : (modeIdx == 1
                        ? (emptyGlassOrnament ? "当前无桌宠与特效，卡片将仅留玻璃" : "隐藏全部文字，仅留特效与桌宠")
                        : (modeIdx == 2
                            ? "仅留居中时间，淡出桌宠与特效"
                            : (idleTextOpacity == 0
                                ? "移开鼠标隐藏文字，悬停恢复"
                                : (idleTextOpacity >= 100 ? "移开鼠标保持主文字常亮" : $"移开淡隐至 {idleTextOpacity}%，悬停恢复"))));
                summaryText.Foreground = emptyGlassOrnament ? accentBlue : subInkBrush;
                modeDim.Label.Foreground = modeIdx == 0 ? inkBrush : subInkBrush;
                modeHide.Label.Foreground = modeIdx == 1 ? inkBrush : subInkBrush;
                modeMinimal.Label.Foreground = modeIdx == 2 ? inkBrush : subInkBrush;
                SyncModeThumb(animate: emitPreview);

                if (!editingReadout) readoutBox.Text = FormatIdleLabel(idleTextOpacity);
                double innerW = Math.Max(0, pillTrack.ActualWidth - 2);
                fillBar.Opacity = idleTextOpacity <= 0 ? 0.0 : (0.45 + 0.55 * (idleTextOpacity / 100.0));
                if (innerW > 1)
                {
                    pillClip.Rect = new Windows.Foundation.Rect(0, 0, pillTrack.ActualWidth, pillTrack.ActualHeight);
                    fillBar.Width = Math.Max(0, innerW * (idleTextOpacity / 100.0));
                }
                if (emitPreview)
                {
                    MarkFormDirty();
                    bridge.PreviewMinimalIdle(idleTextDimEnabled && idleMinimalMode);
                    bridge.PreviewIdleTextOpacity(!idleTextDimEnabled ? 100 : (hideAllText ? -1 : idleTextOpacity));
                }
            }

            void ApplyPointerOpacity(double localX)
            {
                double w = Math.Max(1, pillTrack.ActualWidth);
                int pct = Math.Clamp((int)Math.Round((localX / w) * 100.0), 0, 100);
                if (pct != idleTextOpacity)
                {
                    idleTextOpacity = pct;
                    SyncIdleVisuals(emitPreview: true);
                }
            }

            bool draggingPill = false;
            double? pendingPillX = null;
            bool pillFrameQueued = false;
            void FlushPendingPill(object? s, object a)
            {
                CompositionTarget.Rendering -= FlushPendingPill;
                pillFrameQueued = false;
                if (windowClosed) { pendingPillX = null; return; }
                if (pendingPillX is double x)
                {
                    pendingPillX = null;
                    ApplyPointerOpacity(x);
                }
            }
            void QueuePointerOpacity(double localX)
            {
                pendingPillX = localX;
                if (!pillFrameQueued)
                {
                    pillFrameQueued = true;
                    CompositionTarget.Rendering += FlushPendingPill;
                }
            }
            void EndPillDrag()
            {
                draggingPill = false;
                if (pillFrameQueued)
                {
                    CompositionTarget.Rendering -= FlushPendingPill;
                    pillFrameQueued = false;
                }
                if (!windowClosed && pendingPillX is double x)
                {
                    pendingPillX = null;
                    ApplyPointerOpacity(x);
                }
            }
            Closed += (_, __) => EndPillDrag();
            pillTrack.SizeChanged += (_, __) => SyncIdleVisuals(emitPreview: false);
            pillTrack.PointerPressed += (_, e) =>
            {
                draggingPill = true;
                pillTrack.CapturePointer(e.Pointer);
                ApplyPointerOpacity(e.GetCurrentPoint(pillTrack).Position.X);
                e.Handled = true;
            };
            pillTrack.PointerMoved += (_, e) =>
            {
                if (!draggingPill) return;
                QueuePointerOpacity(e.GetCurrentPoint(pillTrack).Position.X);
                e.Handled = true;
            };
            pillTrack.PointerReleased += (_, e) =>
            {
                if (!draggingPill) return;
                pillTrack.ReleasePointerCapture(e.Pointer);
                EndPillDrag();
                e.Handled = true;
            };
            pillTrack.PointerCaptureLost += (_, __) => EndPillDrag();
            pillTrack.PointerCanceled += (_, __) => EndPillDrag();

            void CommitReadoutInput()
            {
                editingReadout = false;
                string raw = (readoutBox.Text ?? "").Trim().Replace("%", "").Replace("％", "").Trim();
                if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                {
                    idleTextOpacity = Math.Clamp(parsed, 0, 100);
                    SyncIdleVisuals(emitPreview: true);
                }
                else
                {
                    readoutBox.Text = FormatIdleLabel(idleTextOpacity);
                }
            }
            readoutBox.GotFocus += (_, __) =>
            {
                editingReadout = true;
                readoutBox.Text = idleTextOpacity.ToString(CultureInfo.InvariantCulture);
                readoutBox.SelectAll();
            };
            readoutBox.LostFocus += (_, __) => CommitReadoutInput();
            readoutBox.KeyDown += (_, e) =>
            {
                if (e.Key == Windows.System.VirtualKey.Enter)
                {
                    CommitReadoutInput();
                    dimSwitch.Focus(FocusState.Programmatic);
                    e.Handled = true;
                }
                else if (e.Key == Windows.System.VirtualKey.Escape)
                {
                    editingReadout = false;
                    readoutBox.Text = FormatIdleLabel(idleTextOpacity);
                    dimSwitch.Focus(FocusState.Programmatic);
                    e.Handled = true;
                }
            };

            Grid.SetColumn(pillTrack, 0); controlRow.Children.Add(pillTrack);
            Grid.SetColumn(readoutBadge, 1); controlRow.Children.Add(readoutBadge);
            idleInnerStack.Children.Add(controlRevealHost);

            void SelectIdleMode(int choice)
            {
                bool nextHide = choice == 1;
                bool nextMinimal = choice == 2;
                if (hideAllText == nextHide && idleMinimalMode == nextMinimal) return;
                hideAllText = nextHide;
                idleMinimalMode = nextMinimal;
                SetCtrlReveal(!nextHide);
                SyncIdleVisuals(emitPreview: true);
                UpdatePrefSummary();
            }
            modeDim.Btn.Click += (_, __) => SelectIdleMode(0);
            modeHide.Btn.Click += (_, __) => SelectIdleMode(1);
            modeMinimal.Btn.Click += (_, __) => SelectIdleMode(2);

            uint? idleModePointer = null;
            Windows.Foundation.Point idleModePress = default;
            int idleModeAxis = 0, idleModePressedChoice = -1, idleModeLastSlideChoice = -1;
            int IdleModeChoiceAt(double x) => modeHost.ActualWidth > 0
                ? Math.Clamp((int)(x / modeHost.ActualWidth * 3), 0, 2) : -1;
            void SlideIdleModeTo(double x)
            {
                int choice = IdleModeChoiceAt(x);
                if (choice >= 0 && choice != idleModeLastSlideChoice)
                {
                    idleModeLastSlideChoice = choice;
                    SelectIdleMode(choice);
                }
            }
            modeInput.PointerPressed += (_, e) =>
            {
                var pt = e.GetCurrentPoint(modeInput);
                if (idleModePointer.HasValue || (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse && !pt.Properties.IsLeftButtonPressed)) return;
                if (!modeInput.CapturePointer(e.Pointer)) return;
                idleModePointer = e.Pointer.PointerId;
                idleModePress = e.GetCurrentPoint(windowSurface).Position;
                idleModeAxis = 0;
                idleModeLastSlideChoice = -1;
                idleModePressedChoice = IdleModeChoiceAt(pt.Position.X);
                e.Handled = true;
            };
            modeInput.PointerMoved += (_, e) =>
            {
                if (idleModePointer != e.Pointer.PointerId) return;
                var pt = e.GetCurrentPoint(modeInput).Position;
                var gPt = e.GetCurrentPoint(windowSurface).Position;
                double dx = gPt.X - idleModePress.X, dy = gPt.Y - idleModePress.Y;
                if (idleModeAxis == 0 && Math.Max(Math.Abs(dx), Math.Abs(dy)) > 5)
                    idleModeAxis = Math.Abs(dx) >= Math.Abs(dy) ? 1 : 2;
                if (idleModeAxis == 1) SlideIdleModeTo(pt.X);
                e.Handled = true;
            };
            modeInput.PointerReleased += (_, e) =>
            {
                if (idleModePointer != e.Pointer.PointerId) return;
                var pt = e.GetCurrentPoint(modeInput).Position;
                if (idleModeAxis == 1) SlideIdleModeTo(pt.X);
                else if (idleModeAxis == 0 && pt.X >= 0 && pt.X <= modeInput.ActualWidth && pt.Y >= 0 && pt.Y <= modeInput.ActualHeight && IdleModeChoiceAt(pt.X) == idleModePressedChoice)
                    SelectIdleMode(idleModePressedChoice);
                idleModePointer = null;
                try { modeInput.ReleasePointerCapture(e.Pointer); } catch { }
                e.Handled = true;
            };
            modeInput.PointerCanceled += (_, e) =>
            {
                if (idleModePointer != e.Pointer.PointerId) return;
                idleModePointer = null;
                try { modeInput.ReleasePointerCapture(e.Pointer); } catch { }
                SyncModeThumb(animate: false);
            };
            modeInput.PointerCaptureLost += (_, e) =>
            {
                if (idleModePointer == e.Pointer.PointerId)
                {
                    idleModePointer = null;
                    SyncModeThumb(animate: false);
                }
            };

            var detailsCard = new Border
            {
                CornerRadius = new CornerRadius(12),
                Background = inputBackgroundBrush,
                Margin = new Thickness(0, 10, 0, 0),
                Child = idleInnerStack
            };
            var detailsHost = new Border
            {
                Child = detailsCard,
                Visibility = idleTextDimEnabled ? Visibility.Visible : Visibility.Collapsed,
                Opacity = idleTextDimEnabled ? 1 : 0,
                IsHitTestVisible = idleTextDimEnabled
            };
            var idleRevealClip = new RectangleGeometry();
            var idleRevealClock = new Stopwatch();
            bool idleShown = idleTextDimEnabled, idleAnimating = false;
            double idleH = 0, idleFrom = 0, idleTarget = 0, idleOpFrom = 0;
            void FinishIdleReveal()
            {
                CompositionTarget.Rendering -= AnimateIdleReveal;
                idleRevealClock.Stop(); idleAnimating = false; idleH = idleTarget;
                detailsHost.Height = double.NaN; detailsHost.Clip = null;
                detailsHost.Visibility = idleShown ? Visibility.Visible : Visibility.Collapsed;
                detailsHost.Opacity = idleShown ? 1 : 0;
                detailsHost.IsHitTestVisible = idleShown;
                if (idleShown) SyncIdleVisuals(emitPreview: false);
            }
            void AnimateIdleReveal(object? sender, object args)
            {
                if (windowClosed) { FinishIdleReveal(); return; }
                double p = animationSettings.AnimationsEnabled ? Math.Clamp(idleRevealClock.Elapsed.TotalMilliseconds / 220.0, 0, 1) : 1;
                double eased = p * p * (3.0 - 2.0 * p);
                idleH = idleFrom + (idleTarget - idleFrom) * eased;
                detailsHost.Height = Math.Max(0, idleH);
                detailsHost.Opacity = idleOpFrom + ((idleShown ? 1.0 : 0.0) - idleOpFrom) * eased;
                idleRevealClip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, panel.ActualWidth), Math.Max(0, idleH));
                detailsHost.Clip = idleRevealClip;
                if (p >= 1) FinishIdleReveal();
            }
            void SetIdleReveal(bool show)
            {
                if (idleShown == show && !idleAnimating) return;
                idleShown = show;
                idleFrom = idleAnimating ? idleH : (detailsHost.Visibility == Visibility.Collapsed ? 0 : detailsHost.ActualHeight);
                idleOpFrom = detailsHost.Visibility == Visibility.Collapsed ? 0 : detailsHost.Opacity;
                detailsHost.IsHitTestVisible = show;
                if (show)
                {
                    detailsHost.Visibility = Visibility.Visible;
                    detailsHost.Height = double.NaN;
                    detailsCard.Measure(new Windows.Foundation.Size(Math.Max(1, panel.ActualWidth), double.PositiveInfinity));
                    idleTarget = Math.Max(54.0, detailsCard.DesiredSize.Height);
                }
                else
                {
                    idleTarget = 0;
                }
                if (!root.IsLoaded || !animationSettings.AnimationsEnabled) { FinishIdleReveal(); return; }
                detailsHost.Visibility = Visibility.Visible;
                idleRevealClock.Restart();
                if (!idleAnimating) { idleAnimating = true; CompositionTarget.Rendering += AnimateIdleReveal; }
                AnimateIdleReveal(null, null!);
            }
            Closed += (_, __) => { CompositionTarget.Rendering -= AnimateIdleReveal; idleRevealClock.Stop(); };
            panel.Children.Add(detailsHost);

            bool syncingIdleDim = false;
            syncIdleEmptyWarning = () => SyncIdleVisuals(emitPreview: false);
            syncIdleTextDimFromExternal = (enabled, fallbackOpacity) =>
            {
                syncingIdleDim = true;
                try
                {
                    idleTextDimEnabled = enabled;
                    if (fallbackOpacity is int pct) idleTextOpacity = pct;
                    dimSwitch.IsOn = enabled;
                    SetIdleReveal(enabled);
                    SyncIdleVisuals(emitPreview: false);
                }
                finally { syncingIdleDim = false; }
            };
            dimSwitch.Toggled += (_, __) =>
            {
                if (syncingIdleDim) return;
                idleTextDimEnabled = dimSwitch.IsOn;
                if (idleTextDimEnabled && idleTextOpacity >= 100 && !idleMinimalMode && !hideAllText) idleTextOpacity = 50;
                SetIdleReveal(idleTextDimEnabled);
                SyncIdleVisuals(emitPreview: true);
                UpdatePrefSummary();
            };

            SyncIdleVisuals(emitPreview: false);
            card.Child = panel;
            return card;
        }


    }
}
