using System;
using System.Collections.Generic;
using System.Globalization;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;

namespace OffWorkWidget.WinUI
{
    public sealed partial class SettingsWindow
    {
        bool koiMutationPending;
        Action? syncKoiGrowthRow;
        Action<int>? syncSinglePondVariant;

        void BuildKoi3DColonyParameters(
            StackPanel paramStack,
            SolidColorBrush trackInactive,
            ContentControl parameterInteraction,
            ref int rowCount,
            Action<string> SetNotice,
            List<Action> cleanupActions)
        {
            (Border Host, Action<bool, bool> SetShown) CreateKoiRowReveal(FrameworkElement inner, bool initialShow)
            {
                bool shown = initialShow;
                bool disposedReveal = false;
                var host = new Border
                {
                    Child = inner,
                    Visibility = shown ? Visibility.Visible : Visibility.Collapsed,
                    Opacity = shown ? 1 : 0,
                    IsHitTestVisible = shown
                };
                var clip = new RectangleGeometry();
                var clock = new Stopwatch();
                bool anim = false;
                double fromH = 0, targetH = 0, curH = 0, fromOp = shown ? 1 : 0;
                void Finish()
                {
                    if (anim) { CompositionTarget.Rendering -= Step; anim = false; }
                    clock.Stop();
                    if (disposedReveal || windowClosed) return;
                    host.Clip = null;
                    host.Height = double.NaN;
                    host.Opacity = shown ? 1 : 0;
                    host.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
                    host.IsHitTestVisible = shown;
                    curH = shown ? host.ActualHeight : 0;
                }
                void Step(object? s, object e)
                {
                    if (disposedReveal || windowClosed) { Finish(); return; }
                    double t = Math.Clamp(clock.Elapsed.TotalMilliseconds / 220.0, 0, 1);
                    double eased = 1 - Math.Pow(1 - t, 3);
                    curH = fromH + (targetH - fromH) * eased;
                    host.Height = Math.Max(0, curH);
                    host.Opacity = fromOp + ((shown ? 1.0 : 0.0) - fromOp) * eased;
                    clip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, paramStack.ActualWidth), Math.Max(0, curH));
                    host.Clip = clip;
                    if (t >= 1) Finish();
                }
                void SetShown(bool show, bool animate)
                {
                    if (disposedReveal || windowClosed) return;
                    if (shown == show && !anim) return;
                    shown = show;
                    fromH = anim ? curH : (host.Visibility == Visibility.Collapsed ? 0 : host.ActualHeight);
                    fromOp = host.Visibility == Visibility.Collapsed ? 0 : host.Opacity;
                    if (show)
                    {
                        host.Visibility = Visibility.Visible;
                        host.Height = double.NaN;
                        double w = paramStack.ActualWidth > 1 ? paramStack.ActualWidth : 280;
                        inner.Measure(new Windows.Foundation.Size(w, double.PositiveInfinity));
                        targetH = Math.Max(36.0, inner.DesiredSize.Height);
                    }
                    else targetH = 0;
                    host.IsHitTestVisible = show;
                    if (!animate || !root.IsLoaded || !animationSettings.AnimationsEnabled) { Finish(); return; }
                    host.Height = Math.Max(0, fromH);
                    clock.Restart();
                    if (!anim) { anim = true; CompositionTarget.Rendering += Step; }
                    Step(null, null!);
                }
                cleanupActions.Add(() =>
                {
                    disposedReveal = true;
                    if (anim) { CompositionTarget.Rendering -= Step; anim = false; }
                    clock.Stop();
                });
                return (host, SetShown);
            }
            if (rowCount++ > 0)
                paramStack.Children.Add(new Border { Height = 1, Background = dividerBrush, Opacity = 0.55, IsHitTestVisible = false });
            var breedRow = new Grid { Height = 36 };
            breedRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
            breedRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            breedRow.Children.Add(new TextBlock
            {
                Text = "繁殖模式", Foreground = subInkBrush, FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
            });
            var breedCapsule = new Border
            {
                CornerRadius = new CornerRadius(9), Padding = new Thickness(2),
                Background = trackInactive, BorderBrush = dividerBrush, BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
            };
            var breedGrid = new Grid { ColumnSpacing = 2 };
            breedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            breedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var transparentBg = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            var whiteFg = new SolidColorBrush(Microsoft.UI.Colors.White);
            var breedThumbSlide = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(200) };
            var breedThumb = new Border
            {
                CornerRadius = new CornerRadius(7),
                Background = restPresetSelectionBrush,
                BorderBrush = restPresetBorderBrush,
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Left,
                IsHitTestVisible = false
            };
            Grid.SetColumn(breedThumb, 0);
            Grid.SetColumnSpan(breedThumb, 2);
            breedGrid.Children.Add(breedThumb);
            (Button Btn, TextBlock Label) MakeBreedSeg(string label)
            {
                var lbl = new TextBlock
                {
                    Text = label, FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.Normal,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    IsTextScaleFactorEnabled = false
                };
                var btn = new Button
                {
                    Content = lbl, Padding = new Thickness(9, 3, 9, 3), MinHeight = 24, MinWidth = 0,
                    CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(0),
                    Background = transparentBg, HorizontalAlignment = HorizontalAlignment.Stretch, UseSystemFocusVisuals = false
                };
                ApplySegmentHover(btn);
                return (btn, lbl);
            }
            var btnSingle = MakeBreedSeg("单鱼养成");
            var btnBreed = MakeBreedSeg("繁殖模式");
            Grid.SetColumn(btnSingle.Btn, 0);
            Grid.SetColumn(btnBreed.Btn, 1);
            breedGrid.Children.Add(btnSingle.Btn);
            breedGrid.Children.Add(btnBreed.Btn);
            breedCapsule.Child = breedGrid;
            Grid.SetColumn(breedCapsule, 1);
            breedRow.Children.Add(breedCapsule);
            paramStack.Children.Add(breedRow);

            paramStack.Children.Add(new Border { Height = 1, Background = dividerBrush, Opacity = 0.55, IsHitTestVisible = false });
            var growthRow = new Grid { Height = 36 };
            growthRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(54) });
            growthRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            growthRow.Children.Add(new TextBlock
            {
                Text = "成长进度", Foreground = subInkBrush, FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
            });
            var growthInfo = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            var growthValueText = new TextBlock
            {
                Foreground = inkBrush, FontSize = 11.5,
                FontFamily = AppTypography.Numeric, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
            };
            var growthTagText = new TextBlock
            {
                FontSize = 10, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                IsTextScaleFactorEnabled = false
            };
            var birthAmberBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 245, 158, 11));
            var growthTagBorder = new Border
            {
                CornerRadius = new CornerRadius(9), Padding = new Thickness(6, 2, 6, 2),
                Child = growthTagText
            };
            var growthTagBtn = new Button
            {
                Content = growthTagBorder, Padding = new Thickness(0), MinWidth = 0, MinHeight = 0,
                Background = transparentBg, BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(9), IsHitTestVisible = false
            };
            growthTagBtn.Resources.SetResource("ButtonBackgroundPointerOver", transparentBg);
            growthTagBtn.Resources.SetResource("ButtonBackgroundPressed", transparentBg);
            MainWindow.PrewarmKoi3DThumbnailsAsync();
            int lastPondDisplayedCount = -1;
            var birthPreviewContainer = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            var birthPreviewReveal = CreateKoiRowReveal(birthPreviewContainer, initialShow: false);
            bool birthPreviewOpen = false;
            void CloseBirthPreview(bool animate = true)
            {
                if (!birthPreviewOpen) return;
                birthPreviewOpen = false;
                birthPreviewReveal.SetShown(false, animate);
            }
            async void OpenBirthPreviewCard(bool adminForce = false, bool forceRare = false)
            {
                if (windowClosed || koiMutationPending) return;
                koiMutationPending = true; parameterInteraction.IsEnabled = false;
                try
                {
                    var cand = await privacy.WriteAsync(writer => writer.PeekOrRollPendingKoi3DBirth(adminForce, forceRare));
                    if (windowClosed) return;
                    if (!cand.Ready) return;
                    if (cand.IsFullPond)
                    {
                        CloseBirthPreview(animate: true);
                        var birth = await privacy.WriteAsync(writer =>
                        {
                            var outcome = writer.ConfirmKoi3DBirth(out string _, out int variant, bypassPendingCheck: adminForce);
                            return (Outcome: outcome, Variant: variant);
                        });
                        if (windowClosed) return;
                        var outcome = birth.Outcome;
                        int rareVar = birth.Variant;
                        if (outcome != OffWorkWidget.PrivacyStore.Koi3DBirthOutcome.None)
                        {
                            bridge.TriggerKoi3DBirthCeremony(outcome, rareVar);
                            lastPondDisplayedCount = -1;
                            syncKoiGrowthRow?.Invoke();
                        }
                        return;
                    }
                    bool isFemale = cand.Gender == 1;
                    string varName = OffWorkWidget.PrivacyStore.Koi3DVariantName(cand.Variant);
                    var cardStack = new StackPanel { Spacing = 8 };
                    var topRow = new Grid { ColumnSpacing = 10 };
                    topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                    var previewThumb = new Border
                    {
                        Width = 58, Height = 32, CornerRadius = new CornerRadius(8),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new Image
                        {
                            Source = MainWindow.CreateKoi3DVariantThumbnail(cand.Variant),
                            Width = 58, Height = 32, Stretch = Stretch.UniformToFill
                        }
                    };
                    Grid.SetColumn(previewThumb, 0);
                    topRow.Children.Add(previewThumb);

                    var infoCol = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                    var nameRow = new Grid { ColumnSpacing = 5, HorizontalAlignment = HorizontalAlignment.Left };
                    nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var nameTb = new TextBlock
                    {
                        Text = varName, FontFamily = AppTypography.Ui, FontSize = 12.5,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = inkBrush,
                        TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, IsTextScaleFactorEnabled = false
                    };
                    var gBadge = new Border
                    {
                        CornerRadius = new CornerRadius(5), Padding = new Thickness(4, 0, 4, 0), Height = 15,
                        VerticalAlignment = VerticalAlignment.Center,
                        Background = new SolidColorBrush(isFemale ? Windows.UI.Color.FromArgb(28, 236, 72, 153) : Windows.UI.Color.FromArgb(26, 10, 132, 255)),
                        Child = new TextBlock
                        {
                            Text = isFemale ? "♀" : "♂", FontSize = 10, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                            Foreground = new SolidColorBrush(isFemale ? Windows.UI.Color.FromArgb(255, 219, 39, 119) : Windows.UI.Color.FromArgb(255, 10, 132, 255)),
                            VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
                        }
                    };
                    Grid.SetColumn(nameTb, 0); Grid.SetColumn(gBadge, 1);
                    nameRow.Children.Add(nameTb); nameRow.Children.Add(gBadge);
                    infoCol.Children.Add(nameRow);
                    infoCol.Children.Add(new TextBlock
                    {
                        Text = cand.IsRare ? "稀有变异 · 天选锦鲤现世" : "下一胎小鱼预览 · 满意即可接生",
                        FontSize = 10.5,
                        Foreground = cand.IsRare ? birthAmberBrush : subInkBrush,
                        TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, IsTextScaleFactorEnabled = false
                    });
                    Grid.SetColumn(infoCol, 1);
                    topRow.Children.Add(infoCol);
                    cardStack.Children.Add(topRow);

                    var btnRow = new Grid { ColumnSpacing = 8 };
                    btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                    var adoptFg = cand.IsRare ? whiteFg : footerSaveFgBrush;
                    var adoptBtn = new Button
                    {
                        Content = "接生入池", Height = 28, MinHeight = 0, Padding = new Thickness(8, 0, 8, 0),
                        CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0),
                        Background = cand.IsRare ? birthAmberBrush : footerSaveBgBrush, Foreground = adoptFg,
                        FontSize = 11.5, FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                        HorizontalAlignment = HorizontalAlignment.Stretch, IsTextScaleFactorEnabled = false
                    };
                    adoptBtn.Resources.SetResource("ButtonBackgroundPointerOver", cand.IsRare ? birthAmberBrush : footerSaveHoverBrush);
                    adoptBtn.Resources.SetResource("ButtonBackgroundPressed", cand.IsRare ? birthAmberBrush : footerSavePressedBrush);
                    adoptBtn.Resources.SetResource("ButtonForegroundPointerOver", adoptFg);
                    adoptBtn.Resources.SetResource("ButtonForegroundPressed", adoptFg);
                    adoptBtn.Click += async (_, __) =>
                    {
                        if (windowClosed || koiMutationPending) return;
                        koiMutationPending = true; parameterInteraction.IsEnabled = false;
                        try
                        {
                            var birth = await privacy.WriteAsync(writer =>
                            {
                                var outcome = writer.ConfirmKoi3DBirth(out string _, out int variant, bypassPendingCheck: adminForce);
                                return (Outcome: outcome, Variant: variant);
                            });
                            if (windowClosed) return;
                            var outcome = birth.Outcome;
                            int rareVar = birth.Variant;
                            CloseBirthPreview(animate: true);
                            if (outcome != OffWorkWidget.PrivacyStore.Koi3DBirthOutcome.None)
                            {
                                bridge.TriggerKoi3DBirthCeremony(outcome, rareVar);
                                lastPondDisplayedCount = -1;
                                syncKoiGrowthRow?.Invoke();
                            }
                        }
                        catch (Exception _shopEx) when (FeatureFaultBoundary.IsRecoverable(_shopEx)) { if (!windowClosed) SetNotice("操作失败，请稍后重试。"); }
                        finally { koiMutationPending = false; if (!windowClosed) parameterInteraction.IsEnabled = true; }
                    };
                    Grid.SetColumn(adoptBtn, 0);
                    btnRow.Children.Add(adoptBtn);

                    var skipBtn = new Button
                    {
                        Content = "淘汰等下一胎", Height = 28, MinHeight = 0, Padding = new Thickness(8, 0, 8, 0),
                        CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0),
                        Background = inputBackgroundBrush, Foreground = subInkBrush,
                        FontSize = 11.5, FontWeight = Microsoft.UI.Text.FontWeights.Normal,
                        HorizontalAlignment = HorizontalAlignment.Stretch, IsTextScaleFactorEnabled = false
                    };
                    skipBtn.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
                    skipBtn.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
                    skipBtn.Click += async (_, __) =>
                    {
                        if (windowClosed || koiMutationPending) return;
                        koiMutationPending = true; parameterInteraction.IsEnabled = false;
                        try
                        {
                            await privacy.WriteAsync(writer => writer.SkipPendingKoi3DBirth());
                            if (windowClosed) return;
                            CloseBirthPreview(animate: true);
                            lastPondDisplayedCount = -1;
                            syncKoiGrowthRow?.Invoke();
                        }
                        catch (Exception _shopEx) when (FeatureFaultBoundary.IsRecoverable(_shopEx)) { if (!windowClosed) SetNotice("操作失败，请稍后重试。"); }
                        finally { koiMutationPending = false; if (!windowClosed) parameterInteraction.IsEnabled = true; }
                    };
                    Grid.SetColumn(skipBtn, 1);
                    btnRow.Children.Add(skipBtn);
                    cardStack.Children.Add(btnRow);

                    var previewCard = new Border
                    {
                        CornerRadius = new CornerRadius(11),
                        Padding = new Thickness(10, 9, 10, 9),
                        Background = trackInactive,
                        BorderBrush = cand.IsRare ? birthAmberBrush : dividerBrush,
                        BorderThickness = new Thickness(1),
                        Child = cardStack
                    };
                    birthPreviewContainer.Children.Clear();
                    birthPreviewContainer.Children.Add(previewCard);
                    birthPreviewOpen = true;
                    birthPreviewReveal.SetShown(true, true);
                }
                catch (Exception _shopEx) when (FeatureFaultBoundary.IsRecoverable(_shopEx)) { if (!windowClosed) SetNotice("操作失败，请稍后重试。"); }
                finally { koiMutationPending = false; if (!windowClosed) parameterInteraction.IsEnabled = true; }
            }
            growthTagBtn.Click += async (_, __) =>
            {
                if (windowClosed || koiMutationPending) return;
                bool locked = false;
                try
                {
                    PopSoftPill(growthTagBtn);
                    if (privacy.Koi3DBreedingEnabled && privacy.GetKoi3DBreedingSummary().PendingBirth)
                    {
                        if (birthPreviewOpen) CloseBirthPreview(animate: true);
                        else OpenBirthPreviewCard(adminForce: false, forceRare: false);
                        return;
                    }
                    koiMutationPending = true;
                    locked = true;
                    await privacy.WriteAsync(writer =>
                    {
                        writer.RecordKoi3DFeedInteraction();
                        writer.TryRecordKoi3DDailyFeed(out bool _, current);
                    }, OffWorkWidget.PrivacyStore.Changes.Parameters);
                    if (windowClosed) return;
                    syncKoiGrowthRow?.Invoke();
                    SetNotice("已为锦鲤投喂。");
                }
                catch (Exception _shopEx) when (FeatureFaultBoundary.IsRecoverable(_shopEx)) { if (!windowClosed) SetNotice("投喂失败，请稍后重试。"); }
                finally { if (locked) koiMutationPending = false; }
            };

            void SyncBreedCapsule(bool breeding, bool animate = false)
            {
                btnSingle.Label.Foreground = breeding ? subInkBrush : inkBrush;
                btnBreed.Label.Foreground = breeding ? inkBrush : subInkBrush;
                double lw = btnSingle.Btn.ActualWidth;
                double rw = btnBreed.Btn.ActualWidth;
                if (lw <= 1 || rw <= 1) return;
                if (Math.Abs(lw - rw) > 0.5)
                {
                    double eqW = Math.Ceiling(Math.Max(lw, rw));
                    if (btnSingle.Btn.MinWidth < eqW) btnSingle.Btn.MinWidth = eqW;
                    if (btnBreed.Btn.MinWidth < eqW) btnBreed.Btn.MinWidth = eqW;
                }
                breedThumb.Width = breeding ? rw : lw;
                breedThumb.TranslationTransition = animate && animationSettings.AnimationsEnabled ? breedThumbSlide : null;
                breedThumb.Translation = new System.Numerics.Vector3(breeding ? (float)(lw + 2.0) : 0f, 0f, 0f);
            }
            btnSingle.Btn.SizeChanged += (_, __) => SyncBreedCapsule(privacy.Koi3DBreedingEnabled, animate: false);
            btnBreed.Btn.SizeChanged += (_, __) => SyncBreedCapsule(privacy.Koi3DBreedingEnabled, animate: false);
            var variantRow = new Grid { Height = 36 };
            variantRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
            variantRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            variantRow.Children.Add(new TextBlock
            {
                Text = "锦鲤花色", Foreground = subInkBrush, FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
            });
            var variantCapsule = new Border
            {
                CornerRadius = new CornerRadius(9), Padding = new Thickness(3, 2, 3, 2),
                Background = trackInactive, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
            };
            var variantPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 3,
                VerticalAlignment = VerticalAlignment.Center
            };
            LinearGradientBrush MakeKoiSwatch(Windows.UI.Color c1, Windows.UI.Color c2)
            {
                var g = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0.15, 0.1),
                    EndPoint = new Windows.Foundation.Point(0.85, 0.9)
                };
                g.GradientStops.Add(new GradientStop { Color = c1, Offset = 0.0 });
                g.GradientStops.Add(new GradientStop { Color = c2, Offset = 1.0 });
                return g;
            }
            var variantBrushes = new Brush[]
            {
                MakeKoiSwatch(Windows.UI.Color.FromArgb(255, 250, 245, 242), Windows.UI.Color.FromArgb(255, 228, 72, 48)),   // 0 经典红白
                MakeKoiSwatch(Windows.UI.Color.FromArgb(255, 255, 232, 138), Windows.UI.Color.FromArgb(255, 224, 152, 22)),  // 1 招财鎏金
                MakeKoiSwatch(Windows.UI.Color.FromArgb(255, 218, 224, 232), Windows.UI.Color.FromArgb(255, 36, 44, 56)),    // 2 水墨昭和
                MakeKoiSwatch(Windows.UI.Color.FromArgb(255, 224, 242, 254), Windows.UI.Color.FromArgb(255, 86, 154, 196)),  // 3 冰瓷青鲤
                MakeKoiSwatch(Windows.UI.Color.FromArgb(255, 250, 253, 255), Windows.UI.Color.FromArgb(255, 250, 204, 62)),  // 4 琉璃金鲤
                MakeKoiSwatch(Windows.UI.Color.FromArgb(255, 236, 192, 74),  Windows.UI.Color.FromArgb(255, 22, 30, 36))     // 5 墨玉金龙
            };
            var variantPillBg = new SolidColorBrush(Windows.UI.Color.FromArgb(220, 255, 255, 255));
            var variantRings = new Border[6];
            var variantBtns = new Button[6];
            var variantLocks = new FontIcon[6];
            FrameworkElement BuildKoiPreviewTooltip(int variant, bool unlocked)
            {
                var thumbImg = new Image
                {
                    Source = MainWindow.CreateKoi3DVariantThumbnail(variant),
                    Width = 92, Height = 46,
                    Stretch = Stretch.UniformToFill
                };
                var pond = new Border
                {
                    Width = 92, Height = 46, CornerRadius = new CornerRadius(9),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Child = thumbImg,
                    Opacity = unlocked ? 1.0 : 0.72
                };

                string name = OffWorkWidget.PrivacyStore.Koi3DVariantName(variant);
                var box = new StackPanel { Spacing = 4, Padding = new Thickness(0) };
                box.Children.Add(pond);
                box.Children.Add(new TextBlock
                {
                    Text = variant >= 4 ? $"{name} · 隐藏款" : name,
                    FontSize = 11.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    IsTextScaleFactorEnabled = false
                });
                if (!unlocked)
                {
                    box.Children.Add(new TextBlock
                    {
                        Text = "待在繁殖模式孵育解锁",
                        FontSize = 10.5, Opacity = 0.72,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        IsTextScaleFactorEnabled = false
                    });
                }
                return box;
            }
            var variantTooltipUnlockedState = new bool?[6];
            void SyncVariantDots(int selectedVariant)
            {
                for (int vi = 0; vi < 6; vi++)
                {
                    bool unlocked = vi < 4 || privacy.IsKoi3DRareUnlocked(vi);
                    bool active = vi == selectedVariant;
                    // Keep button enabled so hovering locked hidden koi still displays its preview tooltip.
                    variantBtns[vi].IsEnabled = true;
                    variantLocks[vi].Visibility = unlocked ? Visibility.Collapsed : Visibility.Visible;
                    variantRings[vi].Background = active ? variantPillBg : transparentBg;
                    variantRings[vi].BorderBrush = active ? accentBlue : transparentBg;
                    variantRings[vi].Opacity = !unlocked ? 0.42 : (active ? 1.0 : 0.85);
                    if (variantTooltipUnlockedState[vi] != unlocked)
                    {
                        variantTooltipUnlockedState[vi] = unlocked;
                        ToolTipService.SetToolTip(variantBtns[vi], new ToolTip
                        {
                            Content = BuildKoiPreviewTooltip(vi, unlocked),
                            CornerRadius = new CornerRadius(12),
                            Padding = new Thickness(8, 7, 8, 7)
                        });
                    }
                }
            }
            for (int vi = 0; vi < 6; vi++)
            {
                int capturedVariant = vi;
                var dotGrid = new Grid { Width = 14, Height = 14 };
                dotGrid.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(7),
                    Background = variantBrushes[vi],
                    BorderThickness = new Thickness(0.8),
                    BorderBrush = vi >= 4
                        ? new SolidColorBrush(Windows.UI.Color.FromArgb(180, 245, 196, 81))
                        : new SolidColorBrush(Windows.UI.Color.FromArgb(45, 0, 0, 0))
                });
                var lockIcon = new FontIcon
                {
                    Glyph = "\uE72E", FontSize = 7,
                    Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Visibility = Visibility.Collapsed
                };
                variantLocks[vi] = lockIcon;
                dotGrid.Children.Add(lockIcon);
                var ring = new Border
                {
                    Width = 22, Height = 22, CornerRadius = new CornerRadius(7),
                    BorderThickness = new Thickness(1.2), Padding = new Thickness(2),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = dotGrid
                };
                variantRings[vi] = ring;
                var dotBtn = new Button
                {
                    Content = ring, Padding = new Thickness(0), MinWidth = 0, MinHeight = 0,
                    Background = transparentBg, BorderThickness = new Thickness(0),
                    CornerRadius = new CornerRadius(7)
                };
                dotBtn.Resources.SetResource("ButtonBackgroundPointerOver", transparentBg);
                dotBtn.Resources.SetResource("ButtonBackgroundPressed", transparentBg);
                variantBtns[vi] = dotBtn;
                dotBtn.Click += async (_, __) =>
                {
                    if (windowClosed) return;
                    try
                    {
                        if (capturedVariant >= 4 && !privacy.IsKoi3DRareUnlocked(capturedVariant)) return;
                        PopSpringElement(dotBtn);
                        await privacy.WriteAsync(writer => writer.SetKoi3DSingleVariant(capturedVariant));
                        if (windowClosed) return;
                        SyncVariantDots(capturedVariant);
                        syncKoiGrowthRow?.Invoke();
                        syncSinglePondVariant?.Invoke(capturedVariant);
                    }
                    catch (Exception _shopEx) when (FeatureFaultBoundary.IsRecoverable(_shopEx)) { if (!windowClosed) SetNotice("保存失败，请稍后重试。"); }
                };
                if (vi == 4)
                {
                    variantPanel.Children.Add(new Border
                    {
                        Width = 1, Height = 12,
                        Margin = new Thickness(2, 0, 2, 0),
                        Background = dividerBrush,
                        Opacity = 0.85,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }
                variantPanel.Children.Add(dotBtn);
            }
            variantCapsule.Child = variantPanel;
            Grid.SetColumn(variantCapsule, 1);
            variantRow.Children.Add(variantCapsule);

            var dangerRedFg = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 220, 38, 38));
            var dangerRedBg = new SolidColorBrush(Windows.UI.Color.FromArgb(20, 220, 38, 38));
            var dangerRedHover = new SolidColorBrush(Windows.UI.Color.FromArgb(42, 220, 38, 38));
            var softBlueBg = new SolidColorBrush(Windows.UI.Color.FromArgb(22, 10, 132, 255));
            var softBlueHover = new SolidColorBrush(Windows.UI.Color.FromArgb(42, 10, 132, 255));


            TextBox MakeKoiNameBox(string initialText, string placeholder, Brush bg, double height, double fontSize)
            {
                var box = new TextBox
                {
                    Text = initialText, MaxLength = 8, PlaceholderText = placeholder,
                    FontSize = fontSize, FontFamily = AppTypography.Ui,
                    Padding = new Thickness(9, 2, 9, 2), MinWidth = 0, MinHeight = height, Height = height,
                    CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0),
                    Background = bg, Foreground = inkBrush,
                    SelectionHighlightColor = accentBlue, SelectionHighlightColorWhenNotFocused = accentBlue,
                    VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
                    IsSpellCheckEnabled = false, IsTextScaleFactorEnabled = false, UseSystemFocusVisuals = false
                };
                box.Resources.SetResource("TextControlBackground", bg);
                box.Resources.SetResource("TextControlBackgroundPointerOver", bg);
                box.Resources.SetResource("TextControlBackgroundFocused", bg);
                box.Resources.SetResource("TextControlBorderBrush", transparentBg);
                box.Resources.SetResource("TextControlBorderBrushPointerOver", transparentBg);
                box.Resources.SetResource("TextControlBorderBrushFocused", accentBlue);
                box.Resources.SetResource("TextControlBorderThemeThickness", new Thickness(0));
                box.Resources.SetResource("TextControlBorderThemeThicknessFocused", new Thickness(1.2));
                box.Resources.SetResource("TextControlForeground", inkBrush);
                box.Resources.SetResource("TextControlForegroundPointerOver", inkBrush);
                box.Resources.SetResource("TextControlForegroundFocused", inkBrush);
                box.Loaded += (_, __) => HideTextBoxClearButton(box);
                return box;
            }

            var pondInlineContainer = new StackPanel { Spacing = 0, Padding = new Thickness(0, 2, 0, 6) };
            var pondInlineReveal = CreateKoiRowReveal(pondInlineContainer, initialShow: false);
            bool pondInlineExpanded = false;
            Action? refreshPondInlineContent = null;
            Action? closePondInline = null;

            Button MakeKoiNameAction(string label, bool primary)
            {
                var foreground = primary ? footerSaveFgBrush : inkBrush;
                var button = new Button
                {
                    Content = new TextBlock
                    {
                        Text = label, FontFamily = AppTypography.Ui, FontSize = 11.5,
                        Foreground = foreground, IsTextScaleFactorEnabled = false,
                        VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap
                    },
                    Width = 44, Height = 30, MinWidth = 44, MinHeight = 0,
                    Padding = new Thickness(4, 0, 4, 0), CornerRadius = new CornerRadius(7),
                    BorderThickness = new Thickness(0), Background = primary ? footerSaveBgBrush : inputBackgroundBrush,
                    Foreground = foreground, UseSystemFocusVisuals = false,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center
                };
                button.Resources.SetResource("ButtonBackgroundPointerOver", primary ? footerSaveHoverBrush : timeHoverBrush);
                button.Resources.SetResource("ButtonBackgroundPressed", primary ? footerSavePressedBrush : timePressedBrush);
                button.Resources.SetResource("ButtonForegroundPointerOver", foreground);
                button.Resources.SetResource("ButtonForegroundPressed", foreground);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label + "锦鲤名字");
                return button;
            }

            FrameworkElement BuildKoiPondInlinePanel()
            {
                bool isDark = root.ActualTheme == ElementTheme.Dark;
                var cardSolidBg = new SolidColorBrush(isDark ? Windows.UI.Color.FromArgb(255, 48, 48, 54) : Windows.UI.Color.FromArgb(255, 240, 242, 246));
                var inputSolidBg = new SolidColorBrush(isDark ? Windows.UI.Color.FromArgb(255, 34, 34, 38) : Windows.UI.Color.FromArgb(255, 255, 255, 255));

                if (!privacy.Koi3DBreedingEnabled)
                {
                    int curV = privacy.Koi3DSingleVariant;
                    string variantTitle = OffWorkWidget.PrivacyStore.Koi3DVariantName(curV);
                    string savedName = (privacy.Koi3DSingleName ?? "").Trim();
                    var rootBox = new StackPanel { Spacing = 8 };
                    var cardWrap = new Border
                    {
                        CornerRadius = new CornerRadius(11),
                        Padding = new Thickness(10, 9, 10, 9),
                        Background = cardSolidBg,
                        Child = rootBox
                    };

                    var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, VerticalAlignment = VerticalAlignment.Center };
                    var singleThumbImg = new Image { Source = MainWindow.CreateKoi3DVariantThumbnail(curV), Width = 46, Height = 28, Stretch = Stretch.UniformToFill };
                    header.Children.Add(new Border
                    {
                        Width = 46, Height = 28, CornerRadius = new CornerRadius(7),
                        Child = singleThumbImg
                    });
                    var meta = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
                    var titleTb = new TextBlock
                    {
                        FontFamily = AppTypography.Ui, FontSize = 12.5, FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                        Foreground = inkBrush, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1,
                        IsTextScaleFactorEnabled = false
                    };
                    var subTb = new TextBlock
                    {
                        FontFamily = AppTypography.Ui, FontSize = 10.5, Foreground = subInkBrush,
                        IsTextScaleFactorEnabled = false
                    };
                    meta.Children.Add(titleTb);
                    meta.Children.Add(subTb);
                    header.Children.Add(meta);
                    rootBox.Children.Add(header);

                    var viewRow = new Grid { ColumnSpacing = 6 };
                    viewRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    viewRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var renameBtn = new Button
                    {
                        Content = "修改名字", FontFamily = AppTypography.Ui, FontSize = 11.5, FontWeight = Microsoft.UI.Text.FontWeights.Normal,
                        Height = 28, MinHeight = 0, MinWidth = 0, Padding = new Thickness(10, 0, 10, 0),
                        CornerRadius = new CornerRadius(8), Background = inputSolidBg, Foreground = inkBrush,
                        BorderThickness = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch, UseSystemFocusVisuals = false
                    };
                    renameBtn.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
                    renameBtn.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
                    var clearBtn = new Button
                    {
                        Content = "恢复默认", FontFamily = AppTypography.Ui, FontSize = 11.5, FontWeight = Microsoft.UI.Text.FontWeights.Normal,
                        Height = 28, MinHeight = 0, MinWidth = 0, Padding = new Thickness(9, 0, 9, 0),
                        CornerRadius = new CornerRadius(8), Background = transparentBg, Foreground = subInkBrush,
                        BorderThickness = new Thickness(0), UseSystemFocusVisuals = false
                    };
                    clearBtn.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
                    clearBtn.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
                    viewRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    Button MakeSingleReleaseBtn()
                    {
                        var rb = new Button
                        {
                            Content = "放生", FontFamily = AppTypography.Ui, FontSize = 11.5, FontWeight = Microsoft.UI.Text.FontWeights.Normal,
                            Height = 28, MinHeight = 0, MinWidth = 0, Padding = new Thickness(9, 0, 9, 0),
                            CornerRadius = new CornerRadius(8), Background = dangerRedBg, Foreground = dangerRedFg,
                            BorderThickness = new Thickness(0), UseSystemFocusVisuals = false, IsTextScaleFactorEnabled = false
                        };
                        rb.Resources.SetResource("ButtonBackgroundPointerOver", dangerRedHover);
                        rb.Resources.SetResource("ButtonBackgroundPressed", dangerRedHover);
                        ToolTipService.SetToolTip(rb, "放生当前锦鲤，重置为幼鲤重新养成");
                        return rb;
                    }
                    var viewReleaseBtn = MakeSingleReleaseBtn();
                    Grid.SetColumn(renameBtn, 0); viewRow.Children.Add(renameBtn);
                    Grid.SetColumn(clearBtn, 1); viewRow.Children.Add(clearBtn);
                    Grid.SetColumn(viewReleaseBtn, 2); viewRow.Children.Add(viewReleaseBtn);

                    var editRow = new Grid { ColumnSpacing = 5 };
                    editRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    editRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    editRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    editRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var tb = MakeKoiNameBox(savedName, "起个名字", inputSolidBg, 30, 11.5);
                    tb.FontFamily = AppTypography.Ui;
                    var cancelBtn = MakeKoiNameAction("取消", primary: false);
                    var saveBtn = MakeKoiNameAction("保存", primary: true);
                    var editReleaseBtn = MakeSingleReleaseBtn();
                    Grid.SetColumn(tb, 0); editRow.Children.Add(tb);
                    Grid.SetColumn(cancelBtn, 1); editRow.Children.Add(cancelBtn);
                    Grid.SetColumn(saveBtn, 2); editRow.Children.Add(saveBtn);
                    Grid.SetColumn(editReleaseBtn, 3); editRow.Children.Add(editReleaseBtn);

                    var modeHost = new Grid();
                    modeHost.Children.Add(viewRow);
                    modeHost.Children.Add(editRow);
                    rootBox.Children.Add(modeHost);

                    bool isEditingSingle = false;
                    syncSinglePondVariant = nextV =>
                    {
                        curV = nextV;
                        variantTitle = OffWorkWidget.PrivacyStore.Koi3DVariantName(nextV);
                        singleThumbImg.Source = MainWindow.CreateKoi3DVariantThumbnail(nextV);
                        subTb.Text = isEditingSingle ? $"{variantTitle} · 最多 8 字" : variantTitle;
                    };

                    void SetEditMode(bool editing, bool focusInput)
                    {
                        isEditingSingle = editing;
                        savedName = (privacy.Koi3DSingleName ?? "").Trim();
                        bool hasName = !string.IsNullOrEmpty(savedName);
                        titleTb.Text = hasName ? savedName : "给我的锦鲤起名";
                        subTb.Text = editing ? $"{variantTitle} · 最多 8 字" : variantTitle;
                        viewRow.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
                        viewRow.Opacity = editing ? 0 : 1;
                        editRow.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
                        editRow.Opacity = editing ? 1 : 0;
                        if (editing && focusInput)
                        {
                            tb.Text = savedName;
                            DispatcherQueue.TryEnqueue(() => { if (!windowClosed && editRow.Visibility == Visibility.Visible) { tb.Focus(FocusState.Programmatic); tb.SelectAll(); } });
                        }
                    }
                    async void CommitSingleName()
                    {
                        if (windowClosed || koiMutationPending) return;
                        koiMutationPending = true;
                        try
                        {
                            string name = tb.Text;
                            await privacy.WriteAsync(writer => writer.SetKoi3DSingleName(name));
                            if (windowClosed) return;
                            syncKoiGrowthRow?.Invoke();
                            savedName = (privacy.Koi3DSingleName ?? "").Trim();
                            SetEditMode(editing: string.IsNullOrEmpty(savedName), focusInput: false);
                        }
                        catch (Exception _shopEx) when (FeatureFaultBoundary.IsRecoverable(_shopEx)) { if (!windowClosed) SetNotice("保存失败，请稍后重试。"); }
                        finally { koiMutationPending = false; }
                    }
                    void CancelSingleName()
                    {
                        tb.Text = savedName;
                        SetEditMode(editing: false, focusInput: false);
                        if (string.IsNullOrEmpty(savedName)) closePondInline?.Invoke();
                    }
                    tb.KeyDown += (_, ke) =>
                    {
                        if (ke.Key == Windows.System.VirtualKey.Enter) { ke.Handled = true; CommitSingleName(); }
                        else if (ke.Key == Windows.System.VirtualKey.Escape)
                        {
                            ke.Handled = true;
                            CancelSingleName();
                        }
                    };
                    saveBtn.Click += (_, __) => CommitSingleName();
                    cancelBtn.Click += (_, __) => CancelSingleName();
                    renameBtn.Click += (_, __) => SetEditMode(editing: true, focusInput: true);
                    clearBtn.Click += async (_, __) =>
                    {
                        try { await privacy.WriteAsync(writer => writer.SetKoi3DSingleName("")); if (windowClosed) return; syncKoiGrowthRow?.Invoke(); SetEditMode(editing: true, focusInput: true); }
                        catch (Exception _shopEx) when (FeatureFaultBoundary.IsRecoverable(_shopEx)) { if (!windowClosed) SetNotice("保存失败，请稍后重试。"); }
                    };
                    async void HandleSingleRelease()
                    {
                        if (windowClosed || koiMutationPending) return;
                        koiMutationPending = true; parameterInteraction.IsEnabled = false;
                        try
                        {
                            await privacy.WriteAsync(writer => writer.ReleaseSingleKoi3DFish());
                            if (windowClosed) return;
                            savedName = "";
                            tb.Text = "";
                            syncKoiGrowthRow?.Invoke();
                            SetEditMode(editing: true, focusInput: false);
                        }
                        catch (Exception _shopEx) when (FeatureFaultBoundary.IsRecoverable(_shopEx)) { if (!windowClosed) SetNotice("操作失败，请稍后重试。"); }
                        finally { koiMutationPending = false; if (!windowClosed) parameterInteraction.IsEnabled = true; }
                    }
                    viewReleaseBtn.Click += (_, __) => HandleSingleRelease();
                    editReleaseBtn.Click += (_, __) => HandleSingleRelease();

                    SetEditMode(editing: string.IsNullOrEmpty(savedName), focusInput: false);
                    return cardWrap;
                }

                syncSinglePondVariant = null;
                var cardsStack = new StackPanel { Spacing = 6 };
                var fishList = privacy.GetKoi3DBreedingFishList();
                int maleCount = 0, femaleCount = 0;
                foreach (var f in fishList) { if (f.Gender == 1) femaleCount++; else maleCount++; }
                string pairStatus = maleCount > 0 && femaleCount > 0 ? "池内配对活跃" : "单性别巡游中";
                cardsStack.Children.Add(new TextBlock
                {
                    Text = $"{maleCount}♂ {femaleCount}♀ · {pairStatus}",
                    FontSize = 11,
                    Foreground = subInkBrush,
                    Margin = new Thickness(4, 0, 4, 2),
                    IsTextScaleFactorEnabled = false
                });
                bool canRemove = OffWorkWidget.PrivacyStore.Koi3DAdminUnlockAllRare && fishList.Length > OffWorkWidget.PrivacyStore.Koi3DBreedingMinFish;
                foreach (var fish in fishList)
                {
                    int capturedIdx = fish.Index;
                    string curFishName = (fish.CustomName ?? "").Trim();
                    var cardStack = new StackPanel { Spacing = 0 };
                    var card = new Border
                    {
                        CornerRadius = new CornerRadius(11),
                        Padding = new Thickness(8, 7, 8, 7),
                        Background = cardSolidBg,
                        Child = cardStack
                    };

                    var row = new Grid { ColumnSpacing = 8 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var thumb = new Border
                    {
                        Width = 44, Height = 26, CornerRadius = new CornerRadius(6),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new Image
                        {
                            Source = MainWindow.CreateKoi3DVariantThumbnail(fish.Variant),
                            Width = 44, Height = 26, Stretch = Stretch.UniformToFill
                        }
                    };
                    Grid.SetColumn(thumb, 0);
                    row.Children.Add(thumb);

                    var textCol = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
                    var titleName = new TextBlock
                    {
                        FontFamily = AppTypography.Ui, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                        Foreground = inkBrush, IsTextScaleFactorEnabled = false,
                        TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1
                    };
                    var titleMeta = new TextBlock
                    {
                        FontFamily = AppTypography.Ui, FontSize = 10,
                        Foreground = subInkBrush, IsTextScaleFactorEnabled = false,
                        TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1
                    };
                    void SyncFishTexts()
                    {
                        bool named = !string.IsNullOrEmpty(curFishName);
                        titleName.Text = named ? curFishName : fish.VariantName;
                        titleMeta.Text = named
                            ? $"{fish.VariantName} · {fish.Days}/{fish.AdultDays}天"
                            : $"{fish.Days}/{fish.AdultDays}天 · {fish.Scale:0.00}×";
                    }
                    SyncFishTexts();
                    bool isFemale = fish.Gender == 1;
                    var genderBadge = new Border
                    {
                        CornerRadius = new CornerRadius(5),
                        Padding = new Thickness(4, 0, 4, 0),
                        Height = 15,
                        VerticalAlignment = VerticalAlignment.Center,
                        Background = new SolidColorBrush(isFemale
                            ? Windows.UI.Color.FromArgb(28, 236, 72, 153)
                            : Windows.UI.Color.FromArgb(26, 10, 132, 255)),
                        Child = new TextBlock
                        {
                            Text = isFemale ? "♀" : "♂",
                            FontSize = 10,
                            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                            Foreground = new SolidColorBrush(isFemale
                                ? Windows.UI.Color.FromArgb(255, 219, 39, 119)
                                : Windows.UI.Color.FromArgb(255, 10, 132, 255)),
                            VerticalAlignment = VerticalAlignment.Center,
                            IsTextScaleFactorEnabled = false
                        }
                    };
                    var titleLine = new Grid { ColumnSpacing = 5, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
                    titleLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    titleLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    Grid.SetColumn(titleName, 0);
                    Grid.SetColumn(genderBadge, 1);
                    titleLine.Children.Add(titleName);
                    titleLine.Children.Add(genderBadge);
                    textCol.Children.Add(titleLine);
                    textCol.Children.Add(titleMeta);
                    Grid.SetColumn(textCol, 1);
                    row.Children.Add(textCol);

                    var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
                    var editIconBtn = new Button
                    {
                        Content = new FontIcon
                        {
                            Glyph = "\uE70F", FontSize = 11, Foreground = subInkBrush,
                            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                            IsTextScaleFactorEnabled = false
                        },
                        Width = 24, Height = 24, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
                        CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0),
                        Background = inputSolidBg, UseSystemFocusVisuals = false
                    };
                    editIconBtn.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
                    editIconBtn.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
                    ToolTipService.SetToolTip(editIconBtn, "改名");
                    actions.Children.Add(editIconBtn);

                    var pingBtn = new Button
                    {
                        Content = new FontIcon
                        {
                            Glyph = "\uE81D", FontSize = 11, Foreground = accentBlue,
                            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                            IsTextScaleFactorEnabled = false
                        },
                        Width = 24, Height = 24, MinHeight = 0, MinWidth = 0, Padding = new Thickness(0),
                        CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0),
                        Background = softBlueBg, UseSystemFocusVisuals = false
                    };
                    pingBtn.Resources.SetResource("ButtonBackgroundPointerOver", softBlueHover);
                    pingBtn.Resources.SetResource("ButtonBackgroundPressed", softBlueHover);
                    ToolTipService.SetToolTip(pingBtn, "在鱼池中定位");
                    pingBtn.Click += (_, __) => { bridge.PingKoi3DFish(capturedIdx); PopSoftPill(pingBtn); };
                    actions.Children.Add(pingBtn);

                    if (canRemove)
                    {
                        var delBtn = new Button
                        {
                            Content = new FontIcon
                            {
                                Glyph = "\uE74D", FontSize = 11, Foreground = dangerRedFg,
                                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                                IsTextScaleFactorEnabled = false
                            },
                            Width = 24, Height = 24, MinHeight = 0, MinWidth = 0, Padding = new Thickness(0),
                            CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0),
                            Background = dangerRedBg, UseSystemFocusVisuals = false
                        };
                        ToolTipService.SetToolTip(delBtn, "淘汰此鱼");
                        delBtn.Resources.SetResource("ButtonBackgroundPointerOver", dangerRedHover);
                        delBtn.Resources.SetResource("ButtonBackgroundPressed", dangerRedHover);
                        delBtn.Click += async (_, __) =>
                        {
                            if (windowClosed || koiMutationPending) return;
                            koiMutationPending = true; parameterInteraction.IsEnabled = false;
                            try
                            {
                                var result = await privacy.WriteAsync(writer =>
                                {
                                    bool removed = writer.AdminRemoveKoi3DFish(capturedIdx, out string message);
                                    return (Removed: removed, Message: message);
                                });
                                if (windowClosed) return;
                                string msg = result.Message;
                                if (result.Removed)
                                {
                                    syncKoiGrowthRow?.Invoke();
                                    refreshPondInlineContent?.Invoke();
                                }
                                else if (!string.IsNullOrEmpty(msg))
                                    SetNotice(msg);
                            }
                            catch (Exception _shopEx) when (FeatureFaultBoundary.IsRecoverable(_shopEx)) { if (!windowClosed) SetNotice("操作失败，请稍后重试。"); }
                            finally { koiMutationPending = false; if (!windowClosed) parameterInteraction.IsEnabled = true; }
                        };
                        actions.Children.Add(delBtn);
                    }
                    Grid.SetColumn(actions, 2);
                    row.Children.Add(actions);
                    cardStack.Children.Add(row);

                    bool canUserRelease = fishList.Length > OffWorkWidget.PrivacyStore.Koi3DBreedingMinFish;
                    var renameBar = new Grid { ColumnSpacing = 5, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed, Opacity = 0 };
                    renameBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    renameBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    renameBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    if (canUserRelease) renameBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var nameBox = MakeKoiNameBox(curFishName, "起个名字", inputSolidBg, 30, 11.5);
                    var cancelNameBtn = MakeKoiNameAction("取消", primary: false);
                    var saveNameBtn = MakeKoiNameAction("保存", primary: true);
                    Grid.SetColumn(nameBox, 0); renameBar.Children.Add(nameBox);
                    Grid.SetColumn(cancelNameBtn, 1); renameBar.Children.Add(cancelNameBtn);
                    Grid.SetColumn(saveNameBtn, 2); renameBar.Children.Add(saveNameBtn);
                    if (canUserRelease)
                    {
                        var releaseBtn = new Button
                        {
                            Content = "放生", FontFamily = AppTypography.Ui, FontSize = 11.5,
                            Height = 30, MinHeight = 0, MinWidth = 0, Padding = new Thickness(8, 0, 8, 0),
                            CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0),
                            Background = dangerRedBg, Foreground = dangerRedFg, UseSystemFocusVisuals = false,
                            IsTextScaleFactorEnabled = false
                        };
                        releaseBtn.Resources.SetResource("ButtonBackgroundPointerOver", dangerRedHover);
                        releaseBtn.Resources.SetResource("ButtonBackgroundPressed", dangerRedHover);
                        ToolTipService.SetToolTip(releaseBtn, "放生此鱼以腾出鱼池空间（至少保留 2 条）");
                        releaseBtn.Click += async (_, __) =>
                        {
                            if (windowClosed || koiMutationPending) return;
                            koiMutationPending = true; parameterInteraction.IsEnabled = false;
                            try
                            {
                                var result = await privacy.WriteAsync(writer =>
                                {
                                    bool released = writer.ReleaseKoi3DFish(capturedIdx, out string message);
                                    return (Released: released, Message: message);
                                });
                                if (windowClosed) return;
                                string msg = result.Message;
                                if (result.Released)
                                {
                                    lastPondDisplayedCount = -1;
                                    syncKoiGrowthRow?.Invoke();
                                    refreshPondInlineContent?.Invoke();
                                }
                                else if (!string.IsNullOrEmpty(msg))
                                    SetNotice(msg);
                            }
                            catch (Exception _shopEx) when (FeatureFaultBoundary.IsRecoverable(_shopEx)) { if (!windowClosed) SetNotice("操作失败，请稍后重试。"); }
                            finally { koiMutationPending = false; if (!windowClosed) parameterInteraction.IsEnabled = true; }
                        };
                        Grid.SetColumn(releaseBtn, 3);
                        renameBar.Children.Add(releaseBtn);
                    }
                    cardStack.Children.Add(renameBar);

                    void SetCardEditing(bool ed)
                    {
                        renameBar.Visibility = ed ? Visibility.Visible : Visibility.Collapsed;
                        renameBar.Opacity = ed ? 1 : 0;
                        if (ed)
                        {
                            nameBox.Text = curFishName;
                            DispatcherQueue.TryEnqueue(() => { if (!windowClosed && renameBar.Visibility == Visibility.Visible) { nameBox.Focus(FocusState.Programmatic); nameBox.SelectAll(); } });
                        }
                    }
                    void CancelName()
                    {
                        nameBox.Text = curFishName;
                        SetCardEditing(false);
                    }
                    async void SaveName()
                    {
                        if (windowClosed || koiMutationPending) return;
                        koiMutationPending = true;
                        try
                        {
                            string name = nameBox.Text;
                            bool saved = await privacy.WriteAsync(writer => writer.SetKoi3DBreedingFishName(capturedIdx, name));
                            if (windowClosed) return;
                            if (saved)
                                syncKoiGrowthRow?.Invoke();
                            curFishName = OffWorkWidget.Logic.TruncateSafe(nameBox.Text, 8);
                            SyncFishTexts();
                            SetCardEditing(false);
                        }
                        catch (Exception _shopEx) when (FeatureFaultBoundary.IsRecoverable(_shopEx)) { if (!windowClosed) SetNotice("保存失败，请稍后重试。"); }
                        finally { koiMutationPending = false; }
                    }
                    editIconBtn.Click += (_, __) => SetCardEditing(renameBar.Visibility != Visibility.Visible);
                    saveNameBtn.Click += (_, __) => SaveName();
                    cancelNameBtn.Click += (_, __) => CancelName();
                    nameBox.KeyDown += (_, ke) =>
                    {
                        if (ke.Key == Windows.System.VirtualKey.Enter) { ke.Handled = true; SaveName(); }
                        else if (ke.Key == Windows.System.VirtualKey.Escape) { ke.Handled = true; CancelName(); }
                    };
                    cardsStack.Children.Add(card);
                }
                return cardsStack;
            }

            refreshPondInlineContent = () =>
            {
                pondInlineContainer.Children.Clear();
                if (pondInlineExpanded)
                    pondInlineContainer.Children.Add(BuildKoiPondInlinePanel());
            };

            var variantReveal = CreateKoiRowReveal(variantRow, !privacy.Koi3DBreedingEnabled);

            var pondEntryTitle = new TextBlock
            {
                FontSize = 12, Foreground = subInkBrush,
                VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
            };
            var pondEntryValue = new TextBlock
            {
                FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 136,
                IsTextScaleFactorEnabled = false
            };
            var pondEntryChevron = CreateChevron(0);
            var animatePondChevron = CreateChevronAnimation(pondEntryChevron);
            var pondEntryRight = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            pondEntryRight.Children.Add(pondEntryValue);
            var pondEntryGrid = new Grid { ColumnSpacing = 8 };
            pondEntryGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            pondEntryGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            pondEntryGrid.Children.Add(pondEntryTitle);
            Grid.SetColumn(pondEntryRight, 1); pondEntryGrid.Children.Add(pondEntryRight);
            var pondEntryBtn = new Button
            {
                Content = pondEntryGrid, Height = 34, MinHeight = 0, MinWidth = 0,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0),
                Background = transparentBg, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, UseSystemFocusVisuals = false
            };
            var pondEntryChevronSurface = CreateChevronSurface(pondEntryBtn, pondEntryChevron);
            pondEntryRight.Children.Add(pondEntryChevronSurface);
            pondEntryBtn.Resources.SetResource("ButtonBackgroundPointerOver", transparentBg);
            pondEntryBtn.Resources.SetResource("ButtonBackgroundPressed", transparentBg);
            pondEntryBtn.Resources.SetResource("ButtonBorderBrushPointerOver", transparentBg);
            pondEntryBtn.Resources.SetResource("ButtonBorderBrushPressed", transparentBg);
            void SetPondInlineExpanded(bool open, bool animate)
            {
                pondInlineExpanded = open;
                animatePondChevron(open, animate);
                if (open)
                {
                    lastPondDisplayedCount = privacy.Koi3DBreedingEnabled ? privacy.GetKoi3DBreedingSummary().FishCount : 1;
                    pondInlineContainer.Children.Clear();
                    pondInlineContainer.Children.Add(BuildKoiPondInlinePanel());
                }
                pondInlineReveal.SetShown(open, animate);
            }
            pondEntryBtn.Click += (_, __) => SetPondInlineExpanded(!pondInlineExpanded, animate: true);
            closePondInline = () => SetPondInlineExpanded(false, animate: true);

            Grid? adminKoiRow = null;
            Action<bool>? syncAdminBreedButtons = null;
            void SyncKoiGrowthRowCore(bool animateMode)
            {
                bool breeding = privacy.Koi3DBreedingEnabled;
                SyncBreedCapsule(breeding, animate: animateMode);
                variantReveal.SetShown(!breeding, animateMode);
                syncAdminBreedButtons?.Invoke(breeding);
                if (!breeding) CloseBirthPreview(animate: animateMode);
                string customSingleName = (privacy.Koi3DSingleName ?? "").Trim();
                pondEntryTitle.Text = breeding ? "我的鱼池" : "锦鲤名字";
                if (breeding)
                {
                    var bSum = privacy.GetKoi3DBreedingSummary();
                    pondEntryValue.Text = $"{bSum.FishCount} 条锦鲤 · 管理";
                    pondEntryValue.Foreground = inkBrush;
                    if (pondInlineExpanded && lastPondDisplayedCount != bSum.FishCount)
                    {
                        lastPondDisplayedCount = bSum.FishCount;
                        pondInlineContainer.Children.Clear();
                        pondInlineContainer.Children.Add(BuildKoiPondInlinePanel());
                        pondInlineReveal.SetShown(true, true);
                    }
                }
                else
                {
                    bool hasName = !string.IsNullOrEmpty(customSingleName);
                    pondEntryValue.Text = hasName ? customSingleName : "去起名";
                    pondEntryValue.Foreground = hasName ? inkBrush : accentBlue;
                }
                if (breeding)
                {
                    var summary = privacy.GetKoi3DBreedingSummary();
                    growthValueText.Text = $"{summary.FishCount}条 · 产崽{summary.CycleFeedDays}/{summary.CycleTargetDays}";
                    if (summary.PendingBirth)
                    {
                        growthTagText.Text = summary.FishCount >= OffWorkWidget.PrivacyStore.Koi3DBreedingMaxFish ? "锦鲤献瑞" : "点我接生";
                        growthTagBorder.Background = birthAmberBrush;
                        growthTagText.Foreground = whiteFg;
                        growthTagBtn.IsHitTestVisible = true;
                        ToolTipService.SetToolTip(growthTagBtn, summary.FishCount >= OffWorkWidget.PrivacyStore.Koi3DBreedingMaxFish ? "点击揭晓惊喜" : "点击接生小鱼");
                    }
                    else
                    {
                        growthTagText.Text = summary.FedToday ? "今日已喂" : "点鱼喂食";
                        growthTagBorder.Background = summary.FedToday ? new SolidColorBrush(Windows.UI.Color.FromArgb(32, 52, 199, 89)) : inputBackgroundBrush;
                        growthTagText.Foreground = summary.FedToday ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 22, 163, 74)) : subInkBrush;
                        growthTagBtn.IsHitTestVisible = true;
                        ToolTipService.SetToolTip(growthTagBtn, "点击直接投喂锦鲤（开启鼠标穿透时也可用）");
                    }

                }
                else
                {
                    int days = privacy.Koi3DGrowthDays;
                    double scale = privacy.Koi3DGrowthScale;
                    int v = privacy.Koi3DSingleVariant;
                    string stage = OffWorkWidget.PrivacyStore.Koi3DSingleStageName(days);
                    SyncVariantDots(v);
                    bool highlighted = days >= OffWorkWidget.PrivacyStore.Koi3DMaxGrowthDays || privacy.Koi3DFedToday;
                    growthValueText.Text = days >= OffWorkWidget.PrivacyStore.Koi3DMaxGrowthDays ? $"{stage} · 已陪伴 {privacy.Koi3DSingleCompanionDays} 天 · {scale:0.00}×" : $"{stage} · {days}/30 · {scale:0.00}×";
                    growthTagText.Text = days >= OffWorkWidget.PrivacyStore.Koi3DMaxGrowthDays ? "已满级" : privacy.Koi3DFedToday ? "今日已喂" : "点鱼喂食";
                    growthTagBorder.Background = highlighted ? new SolidColorBrush(Windows.UI.Color.FromArgb(32, 52, 199, 89)) : inputBackgroundBrush;
                    growthTagText.Foreground = highlighted ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 22, 163, 74)) : subInkBrush;
                    growthTagBtn.IsHitTestVisible = true;
                    ToolTipService.SetToolTip(growthTagBtn, "点击直接投喂锦鲤（开启鼠标穿透时也可用）");

                }
            }
            syncKoiGrowthRow = () => SyncKoiGrowthRowCore(animateMode: false);
            SyncKoiGrowthRowCore(animateMode: false);
            btnSingle.Btn.Click += async (_, __) =>
            {
                if (windowClosed || koiMutationPending || !privacy.Koi3DBreedingEnabled) return;
                koiMutationPending = true; parameterInteraction.IsEnabled = false;
                try
                {
                    await privacy.WriteAsync(writer => writer.SetKoi3DBreedingEnabled(false));
                    if (windowClosed) return;
                    SyncKoiGrowthRowCore(animateMode: true);
                    if (pondInlineExpanded) SetPondInlineExpanded(true, animate: true);
                }
                catch (Exception _shopEx) when (FeatureFaultBoundary.IsRecoverable(_shopEx)) { if (!windowClosed) SetNotice("保存失败，请稍后重试。"); }
                finally { koiMutationPending = false; if (!windowClosed) parameterInteraction.IsEnabled = true; }
            };
            btnBreed.Btn.Click += async (_, __) =>
            {
                if (windowClosed || koiMutationPending || privacy.Koi3DBreedingEnabled) return;
                koiMutationPending = true; parameterInteraction.IsEnabled = false;
                try
                {
                    await privacy.WriteAsync(writer => writer.SetKoi3DBreedingEnabled(true));
                    if (windowClosed) return;
                    SyncKoiGrowthRowCore(animateMode: true);
                    if (pondInlineExpanded) SetPondInlineExpanded(true, animate: true);
                }
                catch (Exception _shopEx) when (FeatureFaultBoundary.IsRecoverable(_shopEx)) { if (!windowClosed) SetNotice("保存失败，请稍后重试。"); }
                finally { koiMutationPending = false; if (!windowClosed) parameterInteraction.IsEnabled = true; }
            };
            growthInfo.Children.Add(growthValueText);
            growthInfo.Children.Add(growthTagBtn);
            Grid.SetColumn(growthInfo, 1);
            growthRow.Children.Add(growthInfo);
            if (OffWorkWidget.PrivacyStore.Koi3DAdminUnlockAllRare)
            {
                adminKoiRow = new Grid { MinHeight = 32, Margin = new Thickness(0, 2, 0, 2) };
                adminKoiRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
                adminKoiRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                adminKoiRow.Children.Add(new TextBlock
                {
                    Text = "管理测试", Foreground = subInkBrush, FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 0, 0),
                    IsTextScaleFactorEnabled = false
                });
                var adminBtnRows = new StackPanel
                {
                    Spacing = 5,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var adminBreedBtns = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 5,
                    HorizontalAlignment = HorizontalAlignment.Right
                };
                var adminHungryBtns = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 5,
                    HorizontalAlignment = HorizontalAlignment.Right
                };
                Button MakeAdminPill(string text)
                {
                    var b = new Button
                    {
                        Content = text, FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        Height = 24, MinHeight = 24, MinWidth = 0, Padding = new Thickness(8, 0, 8, 0),
                        CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0),
                        Background = inputBackgroundBrush, Foreground = inkBrush,
                        IsTextScaleFactorEnabled = false
                    };
                    b.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
                    b.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
                    return b;
                }
                var btnBirthNow = MakeAdminPill("立即接生");
                btnBirthNow.Click += (_, __) =>
                {
                    PopSoftPill(btnBirthNow);
                    OpenBirthPreviewCard(adminForce: true, forceRare: false);
                };
                var btnRareNow = MakeAdminPill("稀有动画");
                btnRareNow.Click += (_, __) =>
                {
                    PopSoftPill(btnRareNow);
                    OpenBirthPreviewCard(adminForce: true, forceRare: true);
                };
                var btnKillFish = MakeAdminPill("鱼池淘汰");
                btnKillFish.Click += (_, __) => SetPondInlineExpanded(true, animate: true);
                var btnHungry3 = MakeAdminPill("模拟饿3h");
                btnHungry3.Click += (_, __) => { privacy.AdminSetKoi3DHungryHours(3.2); PopSoftPill(btnHungry3); };
                var btnHungry4 = MakeAdminPill("模拟饿4h");
                btnHungry4.Click += (_, __) => { privacy.AdminSetKoi3DHungryHours(4.2); PopSoftPill(btnHungry4); };
                adminBreedBtns.Children.Add(btnBirthNow);
                adminBreedBtns.Children.Add(btnRareNow);
                adminBreedBtns.Children.Add(btnKillFish);
                adminHungryBtns.Children.Add(btnHungry3);
                adminHungryBtns.Children.Add(btnHungry4);
                adminBtnRows.Children.Add(adminBreedBtns);
                adminBtnRows.Children.Add(adminHungryBtns);
                syncAdminBreedButtons = isBreeding =>
                {
                    adminBreedBtns.Visibility = isBreeding ? Visibility.Visible : Visibility.Collapsed;
                };
                syncAdminBreedButtons(privacy.Koi3DBreedingEnabled);
                Grid.SetColumn(adminBtnRows, 1);
                adminKoiRow.Children.Add(adminBtnRows);
            }
            paramStack.Children.Add(variantReveal.Host);
            paramStack.Children.Add(growthRow);
            paramStack.Children.Add(birthPreviewReveal.Host);
            paramStack.Children.Add(new Border { Height = 1, Background = dividerBrush, Opacity = 0.55, IsHitTestVisible = false });
            paramStack.Children.Add(pondEntryBtn);
            paramStack.Children.Add(pondInlineReveal.Host);

            var hungryRow = new Grid { Height = 36 };
            hungryRow.ColumnDefinitions.Add(new ColumnDefinition());
            hungryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            hungryRow.Children.Add(new TextBlock
            {
                Text = "锦鲤讨食", Foreground = subInkBrush, FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
            });
            var hungrySwitch = CreateGreenSwitch(privacy.Koi3DHungryInteractionEnabled);
            // The pressed knob grows beyond its track; keep it inside the parameter panel's clip.
            hungrySwitch.Margin = new Thickness(0, 0, 10, 0);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(hungrySwitch, "锦鲤讨食");
            Grid.SetColumn(hungrySwitch, 1);
            hungryRow.Children.Add(hungrySwitch);
            paramStack.Children.Add(hungryRow);
            var hungryOptions = BuildKoiHungryTimeControl(message => SetNotice(message));
            var hungryReveal = CreateKoiRowReveal(hungryOptions, privacy.Koi3DHungryInteractionEnabled);
            paramStack.Children.Add(hungryReveal.Host);

            int hungrySaveRevision = 0;
            bool syncingHungrySwitch = false;
            hungrySwitch.Toggled += async (_, __) =>
            {
                if (windowClosed || syncingHungrySwitch) return;
                int revision = ++hungrySaveRevision;
                bool enabled = hungrySwitch.IsOn;
                try
                {
                    try { await privacy.WriteAsync(writer => writer.SetKoi3DHungryInteractionEnabled(enabled)); }
                    catch (Exception _shopEx) when (FeatureFaultBoundary.IsRecoverable(_shopEx)) { if (!windowClosed) SetNotice("保存失败，请稍后重试。"); }
                    if (windowClosed || revision != hungrySaveRevision) return;
                    syncingHungrySwitch = true;
                    try
                    {
                        hungrySwitch.IsOn = privacy.Koi3DHungryInteractionEnabled;
                        hungryReveal.SetShown(hungrySwitch.IsOn, true);
                    }
                    finally { syncingHungrySwitch = false; }
                }
                catch (Exception _shopEx) when (FeatureFaultBoundary.IsRecoverable(_shopEx)) { if (!windowClosed) SetNotice("保存失败，请稍后重试。"); }
            };
            if (adminKoiRow != null)
            {
                paramStack.Children.Add(adminKoiRow);
            }

        }
    }
}
