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
        FrameworkElement BuildEffectShop()
        {
            koiMutationPending = false;
            bool shopActionPending = false;
            var details = new StackPanel { Spacing = 6 };
            var coinJarRow = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            coinJarRow.ColumnDefinitions.Add(new ColumnDefinition());
            coinJarRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var coinJarLabels = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            coinJarLabels.Children.Add(new TextBlock { Text = "显示金币罐", FontSize = 13, Foreground = inkBrush });
            coinJarStealthHint = new TextBlock { Text = "防窥模式下暂隐", FontSize = 11, Foreground = subInkBrush, Visibility = Visibility.Collapsed };
            coinJarLabels.Children.Add(coinJarStealthHint);
            coinJarRow.Children.Add(coinJarLabels);
            showCoinJar = CreateGreenSwitch(current.ShowCoinJar);
            showCoinJar.Toggled += (_, __) => bridge.PreviewShowCoinJar(showCoinJar.IsOn);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(showCoinJar, "显示金币罐");
            Grid.SetColumn(showCoinJar, 1); coinJarRow.Children.Add(showCoinJar);
            details.Children.Add(coinJarRow);

            var activeLabel = new TextBlock { FontSize = 11.5, FontWeight = Microsoft.UI.Text.FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false };
            Border? animationsDisabledBanner = null;
            var notice = new TextBlock { FontSize = 12, Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
            void SetNotice(string message)
            {
                if (windowClosed) return;
                notice.Text = message;
                notice.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            }
            var parameterPanel = new StackPanel { Spacing = 0 };
            Action? resetCurrentEffect = null;
            var resetPillContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            resetPillContent.Children.Add(new FontIcon
            {
                Glyph = "\uE72C", FontSize = 10.5,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                Foreground = subInkBrush, VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
            });
            resetPillContent.Children.Add(new TextBlock
            {
                Text = "恢复默认", FontSize = 11.5, Foreground = subInkBrush,
                VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
            });
            var resetPill = new Button
            {
                Content = resetPillContent, Height = 24, MinWidth = 0, Padding = new Thickness(9, 0, 10, 0),
                CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(0),
                Background = inputBackgroundBrush, VerticalAlignment = VerticalAlignment.Center
            };
            resetPill.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
            resetPill.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
            resetPill.Click += (_, __) => { PopSpringElement(resetPill); resetCurrentEffect?.Invoke(); };
            TextBlock? parameterTitleBlock = null;
            var parameterSection = CreateOptionsSection("特效设置", parameterPanel, null, null, resetPill, onTitleCreated: tb => parameterTitleBlock = tb);
            var parameterBodyStack = new StackPanel { Spacing = 0 };
            parameterBodyStack.Children.Add(new Border { Height = 1, Background = dividerBrush, Margin = new Thickness(0, 6, 0, 2) });
            parameterBodyStack.Children.Add(parameterSection);
            var parameterInteraction = new ContentControl
            {
                Content = parameterBodyStack, IsTabStop = false,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Top
            };
            var parameterBody = new Border { Child = parameterInteraction, Padding = new Thickness(0, 0, 0, 2), VerticalAlignment = VerticalAlignment.Top };
            var parameterHost = new Grid { Height = 0, Opacity = 0 };
            parameterHost.Children.Add(parameterBody);
            var parameterClip = new RectangleGeometry();
            var revealClock = new Stopwatch();
            bool? showParameters = null;
            double revealHeight = 0, velocity = 0, fullHeight = 0;
            void FinishParameterMotion()
            {
                CompositionTarget.Rendering -= MoveParameters;
                revealClock.Reset();
                velocity = 0;
                bool visible = showParameters == true;
                parameterHost.Height = visible ? double.NaN : 0;
                parameterHost.Opacity = visible ? 1 : 0;
                parameterBody.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                parameterHost.Clip = null;
            }
            void MoveParameters(object? sender, object args)
            {
                if (windowClosed) { FinishParameterMotion(); return; }
                double dt = Math.Clamp(revealClock.Elapsed.TotalSeconds, 0.001, 0.05);
                revealClock.Restart();
                double target = showParameters == true ? fullHeight : 0;
                // Exact critically damped spring step, including velocity when the target reverses.
                const double rate = 23;
                double offset = revealHeight - target, slope = velocity + rate * offset;
                double decay = Math.Exp(-rate * dt);
                revealHeight = target + (offset + slope * dt) * decay;
                velocity = (velocity - rate * slope * dt) * decay;
                parameterHost.Height = Math.Max(0, revealHeight);
                parameterHost.Opacity = Math.Clamp(revealHeight / Math.Max(1, fullHeight), 0, 1);
                parameterClip.Rect = new Windows.Foundation.Rect(0, 0, parameterHost.ActualWidth, parameterHost.Height);
                parameterHost.Clip = parameterClip;
                if (!animationSettings.AnimationsEnabled || (Math.Abs(offset) < .15 && Math.Abs(velocity) < 3))
                    FinishParameterMotion();
            }
            void ShowParameters(bool visible)
            {
                if (showParameters == visible)
                {
                    if (visible && revealClock.IsRunning && parameterHost.ActualWidth > 0)
                    {
                        parameterBody.Measure(new Windows.Foundation.Size(parameterHost.ActualWidth, double.PositiveInfinity));
                        fullHeight = parameterBody.DesiredSize.Height;
                    }
                    return;
                }
                bool animate = showParameters.HasValue && parameterHost.ActualWidth > 0 && animationSettings.AnimationsEnabled;
                showParameters = visible;
                parameterHost.IsHitTestVisible = visible;
                if (!animate) { FinishParameterMotion(); return; }
                if (!revealClock.IsRunning) revealHeight = parameterHost.ActualHeight;
                parameterBody.Visibility = Visibility.Visible;
                parameterBody.Measure(new Windows.Foundation.Size(parameterHost.ActualWidth, double.PositiveInfinity));
                fullHeight = parameterBody.DesiredSize.Height;
                parameterHost.Height = revealHeight;
                if (!revealClock.IsRunning)
                {
                    revealClock.Start();
                    CompositionTarget.Rendering += MoveParameters;
                }
            }
            Closed += (_, __) => { CompositionTarget.Rendering -= MoveParameters; revealClock.Reset(); };
            int displayedEffect = -1;
            int pendingParamEffect = 0;
            OffWorkWidget.EffectParameters? pendingParamValue = null;
            Microsoft.UI.Dispatching.DispatcherQueueTimer? paramSaveTimer = null;
            async void FlushPendingEffectParameters()
            {
                paramSaveTimer?.Stop();
                if (pendingParamEffect == 0 || pendingParamValue is not OffWorkWidget.EffectParameters toSave) return;
                int targetEffect = pendingParamEffect;
                pendingParamEffect = 0;
                pendingParamValue = null;
                try { await privacy.WriteAsync(writer => writer.SetEffectParameters(targetEffect, toSave)); }
                catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex))
                {
                    if (!windowClosed) SetNotice("保存失败，请稍后重试。");
                }
            }
            void QueueEffectParameterSave(int targetEffect, OffWorkWidget.EffectParameters nextValue)
            {
                if (pendingParamEffect != 0 && pendingParamEffect != targetEffect)
                    FlushPendingEffectParameters();
                pendingParamEffect = targetEffect;
                pendingParamValue = nextValue;
                if (paramSaveTimer == null)
                {
                    paramSaveTimer = DispatcherQueue.CreateTimer();
                    paramSaveTimer.Interval = TimeSpan.FromMilliseconds(150);
                    paramSaveTimer.IsRepeating = false;
                    paramSaveTimer.Tick += (_, __) => FlushPendingEffectParameters();
                }
                paramSaveTimer.Stop();
                paramSaveTimer.Start();
            }
            var parameterCleanupActions = new List<Action>();
            void CleanupCurrentParameters()
            {
                if (parameterCleanupActions.Count == 0) return;
                foreach (var cleanup in parameterCleanupActions)
                {
                    try { cleanup(); } catch { }
                }
                parameterCleanupActions.Clear();
            }
            Closed += (_, __) => { FlushPendingEffectParameters(); CleanupCurrentParameters(); };
            void RefreshParameters(int effect)
            {
                if (effect == displayedEffect) return;
                FlushPendingEffectParameters();
                CleanupCurrentParameters();
                displayedEffect = effect;
                if (parameterTitleBlock != null)
                {
                    parameterTitleBlock.Text = OffWorkWidget.EffectCatalog.TryGet(effect, out var titleDesc)
                        ? titleDesc.ParameterSectionTitle
                        : "特效设置";
                }
                syncKoiGrowthRow = null;
                syncSinglePondVariant = null;
                parameterPanel.Children.Clear();
                if (effect == 0 || !privacy.EffectUnlocked(effect)) return;
                var value = privacy.GetEffectParameters(effect);
                var paramStack = new StackPanel { Spacing = 0 };
                var trackInactive = new SolidColorBrush(Windows.UI.Color.FromArgb(46, 128, 128, 136));
                var thumbWhite = new SolidColorBrush(Microsoft.UI.Colors.White);
                int rowCount = 0;
                void AddSlider(string label, double min, double max, double step, double initial, Func<double, string> format,
                    Func<OffWorkWidget.EffectParameters, double, OffWorkWidget.EffectParameters> update)
                {
                    if (rowCount++ > 0)
                        paramStack.Children.Add(new Border { Height = 1, Background = dividerBrush, Opacity = 0.55, IsHitTestVisible = false });
                    var row = new Grid { Height = 36 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
                    row.Children.Add(new TextBlock
                    {
                        Text = label, Foreground = subInkBrush, FontSize = 12,
                        VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
                    });
                    var slider = new Slider
                    {
                        Minimum = min, Maximum = max, StepFrequency = step, SmallChange = step,
                        Value = initial, IsThumbToolTipEnabled = false,
                        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0)
                    };
                    slider.Resources.SetResource("SliderTrackValueFill", footerSaveBgBrush);
                    slider.Resources.SetResource("SliderTrackValueFillPointerOver", footerSaveBgBrush);
                    slider.Resources.SetResource("SliderTrackValueFillPressed", footerSaveBgBrush);
                    slider.Resources.SetResource("SliderTrackFill", trackInactive);
                    slider.Resources.SetResource("SliderTrackFillPointerOver", trackInactive);
                    slider.Resources.SetResource("SliderTrackFillPressed", trackInactive);
                    slider.Resources.SetResource("SliderThumbBackground", thumbWhite);
                    slider.Resources.SetResource("SliderThumbBackgroundPointerOver", thumbWhite);
                    slider.Resources.SetResource("SliderThumbBackgroundPressed", thumbWhite);
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(slider, label);
                    Grid.SetColumn(slider, 1);
                    row.Children.Add(slider);
                    var readoutBinding = CreateSliderReadout(slider, initial, min, max, step, format, label);
                    var readout = readoutBinding.View;
                    Grid.SetColumn(readout, 2);
                    row.Children.Add(readout);
                    paramStack.Children.Add(row);
                    slider.ValueChanged += (_, args) =>
                    {
                        if (displayedEffect != effect) return;
                        double next = Math.Round(args.NewValue, 1);

                        var changed = update(value, next);
                        if (value == changed)
                        {
                            readoutBinding.Sync(next);
                            return;
                        }
                        value = changed;
                        readoutBinding.Sync(next);
                        QueueEffectParameterSave(effect, changed);
                    };
                }
                if (effect == 25)
                {
                    rowCount++;
                    var qRow = new Grid { Height = 38 };
                    qRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
                    qRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    qRow.Children.Add(new TextBlock
                    {
                        Text = "贴图画质", Foreground = subInkBrush, FontSize = 12,
                        VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
                    });
                    var capsule = new Border
                    {
                        Height = 26, CornerRadius = new CornerRadius(13), Padding = new Thickness(2),
                        Background = inputBackgroundBrush, HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    var segGrid = new Grid { ColumnSpacing = 2 };
                    segGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    segGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var transparentBg = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                    (Button Btn, Border Pill, TextBlock Label) MakeQualityBtn(string text)
                    {
                        var lbl = new TextBlock
                        {
                            Text = text, FontSize = 11.5, FontWeight = Microsoft.UI.Text.FontWeights.Normal,
                            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                            IsTextScaleFactorEnabled = false
                        };
                        var pill = new Border
                        {
                            Height = 22, MinWidth = 64, Padding = new Thickness(10, 0, 10, 0),
                            CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(1), Child = lbl
                        };
                        var btn = new Button
                        {
                            Content = pill, Padding = new Thickness(0), MinHeight = 0, MinWidth = 0,
                            CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(0),
                            Background = transparentBg, VerticalAlignment = VerticalAlignment.Center
                        };
                        ApplySegmentHover(btn, pill);
                        return (btn, pill, lbl);
                    }
                    var btn2k = MakeQualityBtn("2K 标准");
                    var btn4k = MakeQualityBtn("4K 超清");
                    Grid.SetColumn(btn2k.Btn, 0);
                    Grid.SetColumn(btn4k.Btn, 1);
                    segGrid.Children.Add(btn2k.Btn);
                    segGrid.Children.Add(btn4k.Btn);
                    capsule.Child = segGrid;
                    Grid.SetColumn(capsule, 1);
                    qRow.Children.Add(capsule);
                    paramStack.Children.Add(qRow);

                    void SyncQualityCapsule(int q)
                    {
                        bool is4k = q == 1;
                        btn2k.Pill.Background = is4k ? transparentBg : restPresetSelectionBrush;
                        btn2k.Pill.BorderBrush = is4k ? transparentBg : restPresetBorderBrush;
                        btn2k.Label.Foreground = is4k ? subInkBrush : inkBrush;
                        btn4k.Pill.Background = is4k ? restPresetSelectionBrush : transparentBg;
                        btn4k.Pill.BorderBrush = is4k ? restPresetBorderBrush : transparentBg;
                        btn4k.Label.Foreground = is4k ? inkBrush : subInkBrush;
                    }
                    SyncQualityCapsule(privacy.EarthTextureQuality);
                    btn2k.Btn.Click += async (_, __) =>
                    {
                        try { await privacy.WriteAsync(writer => writer.SetEarthTextureQuality(0)); if (windowClosed) return; SyncQualityCapsule(privacy.EarthTextureQuality); PopSoftPill(btn2k.Pill); }
                        catch (Exception _shopEx) when (FeatureFaultBoundary.IsRecoverable(_shopEx)) { if (!windowClosed) SetNotice("保存失败，请稍后重试。"); }
                    };
                    btn4k.Btn.Click += async (_, __) =>
                    {
                        try { await privacy.WriteAsync(writer => writer.SetEarthTextureQuality(1)); if (windowClosed) return; SyncQualityCapsule(privacy.EarthTextureQuality); PopSoftPill(btn4k.Pill); }
                        catch (Exception _shopEx) when (FeatureFaultBoundary.IsRecoverable(_shopEx)) { if (!windowClosed) SetNotice("保存失败，请稍后重试。"); }
                    };

                    if (rowCount++ > 0)
                        paramStack.Children.Add(new Border { Height = 1, Background = dividerBrush, Opacity = 0.55, IsHitTestVisible = false });
                    var solarRow = new Grid { Height = 38 };
                    solarRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
                    solarRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    solarRow.Children.Add(new TextBlock
                    {
                        Text = "昼夜模式", Foreground = subInkBrush, FontSize = 12,
                        VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
                    });
                    var solarCapsule = new Border
                    {
                        Height = 26, CornerRadius = new CornerRadius(13), Padding = new Thickness(2),
                        Background = inputBackgroundBrush, HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    var solarGrid = new Grid { ColumnSpacing = 2 };
                    solarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    solarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var btnClassic = MakeQualityBtn("经典自转");
                    var btnRealSolar = MakeQualityBtn("实时太阳");
                    Grid.SetColumn(btnClassic.Btn, 0);
                    Grid.SetColumn(btnRealSolar.Btn, 1);
                    solarGrid.Children.Add(btnClassic.Btn);
                    solarGrid.Children.Add(btnRealSolar.Btn);
                    solarCapsule.Child = solarGrid;
                    Grid.SetColumn(solarCapsule, 1);
                    solarRow.Children.Add(solarCapsule);
                    paramStack.Children.Add(solarRow);

                    void SyncSolarCapsule(bool realSolar)
                    {
                        btnClassic.Pill.Background = realSolar ? transparentBg : restPresetSelectionBrush;
                        btnClassic.Pill.BorderBrush = realSolar ? transparentBg : restPresetBorderBrush;
                        btnClassic.Label.Foreground = realSolar ? subInkBrush : inkBrush;
                        btnRealSolar.Pill.Background = realSolar ? restPresetSelectionBrush : transparentBg;
                        btnRealSolar.Pill.BorderBrush = realSolar ? restPresetBorderBrush : transparentBg;
                        btnRealSolar.Label.Foreground = realSolar ? inkBrush : subInkBrush;
                    }
                    SyncSolarCapsule(privacy.EarthRealSolarSync);
                    btnClassic.Btn.Click += async (_, __) =>
                    {
                        try { await privacy.WriteAsync(writer => writer.SetEarthRealSolarSync(false)); if (windowClosed) return; SyncSolarCapsule(privacy.EarthRealSolarSync); PopSoftPill(btnClassic.Pill); }
                        catch (Exception _shopEx) when (FeatureFaultBoundary.IsRecoverable(_shopEx)) { if (!windowClosed) SetNotice("保存失败，请稍后重试。"); }
                    };
                    btnRealSolar.Btn.Click += async (_, __) =>
                    {
                        try { await privacy.WriteAsync(writer => writer.SetEarthRealSolarSync(true)); if (windowClosed) return; SyncSolarCapsule(privacy.EarthRealSolarSync); PopSoftPill(btnRealSolar.Pill); }
                        catch (Exception _shopEx) when (FeatureFaultBoundary.IsRecoverable(_shopEx)) { if (!windowClosed) SetNotice("保存失败，请稍后重试。"); }
                    };
                }

                var descriptor = OffWorkWidget.EffectCatalog.Get(effect);
                if (descriptor.HasCountSlider)
                {
                    AddSlider("数量", descriptor.MinCount, descriptor.MaxCount, 1, Math.Clamp(value.Count, descriptor.MinCount, descriptor.MaxCount), v => v.ToString("0", CultureInfo.InvariantCulture), (p, n) => p with { Count = (int)n });
                }
                if (descriptor.HasSpeedSlider)
                    AddSlider("速度", .3, 2.2, .1, value.Speed, v => v.ToString("0.0", CultureInfo.InvariantCulture) + "×", (p, n) => p with { Speed = n });
                if (effect == OffWorkWidget.EffectCatalog.Koi3DId)
                    BuildKoi3DColonyParameters(paramStack, trackInactive, parameterInteraction, ref rowCount, SetNotice, parameterCleanupActions);
                if (descriptor.HasSizeSlider)
                    AddSlider("大小", .5, 1.8, .1, value.Size, v => v.ToString("0.0", CultureInfo.InvariantCulture) + "×", (p, n) => p with { Size = n });
                if (effect == 23)
                {
                    var waterStyleRow = new Grid { Height = 34 };
                    waterStyleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
                    waterStyleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    waterStyleRow.Children.Add(new TextBlock
                    {
                        Text = "水体配色", Foreground = subInkBrush, FontSize = 12,
                        VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
                    });
                    var waterCapsule = new Border
                    {
                        CornerRadius = new CornerRadius(9), Padding = new Thickness(2),
                        Background = trackInactive, BorderBrush = dividerBrush, BorderThickness = new Thickness(1),
                        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
                    };
                    var waterTrackHost = new Grid();
                    var waterThumb = new Border
                    {
                        CornerRadius = new CornerRadius(7), Height = 24,
                        Background = restPresetSelectionBrush, BorderBrush = restPresetBorderBrush, BorderThickness = new Thickness(1),
                        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                        IsHitTestVisible = false
                    };
                    var waterThumbSlide = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(220) };
                    var waterPanel = new Grid { ColumnSpacing = 2 };
                    waterPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    waterPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    var waterTransparentBg = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                    (Button Btn, TextBlock Label) MakeWaterBtn(string text)
                    {
                        var lbl = new TextBlock { Text = text, FontSize = 11.5, FontWeight = Microsoft.UI.Text.FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false };
                        var b = new Button
                        {
                            Content = lbl, Height = 24, MinHeight = 0, MinWidth = 0, Padding = new Thickness(10, 0, 10, 0),
                            CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(0),
                            Background = waterTransparentBg, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center,
                            UseSystemFocusVisuals = false
                        };
                        b.Resources.SetResource("ButtonBackgroundPointerOver", waterTransparentBg);
                        b.Resources.SetResource("ButtonBackgroundPressed", waterTransparentBg);
                        return (b, lbl);
                    }
                    var btnWaterNew = MakeWaterBtn("清泉幽蓝");
                    var btnWaterClassic = MakeWaterBtn("经典墨青");
                    Grid.SetColumn(btnWaterNew.Btn, 0); waterPanel.Children.Add(btnWaterNew.Btn);
                    Grid.SetColumn(btnWaterClassic.Btn, 1); waterPanel.Children.Add(btnWaterClassic.Btn);
                    waterTrackHost.Children.Add(waterThumb);
                    waterTrackHost.Children.Add(waterPanel);
                    waterCapsule.Child = waterTrackHost;
                    Grid.SetColumn(waterCapsule, 1);
                    waterStyleRow.Children.Add(waterCapsule);
                    paramStack.Children.Add(waterStyleRow);

                    void SyncWaterStyleCapsule(int style, bool animate)
                    {
                        if (windowClosed) return;
                        bool isClassic = style == 1;
                        btnWaterNew.Label.Foreground = isClassic ? subInkBrush : inkBrush;
                        btnWaterClassic.Label.Foreground = isClassic ? inkBrush : subInkBrush;
                        double lw = btnWaterNew.Btn.ActualWidth;
                        double rw = btnWaterClassic.Btn.ActualWidth;
                        // Hidden or detached controls may stay unmeasured indefinitely.
                        // Loaded/SizeChanged will retry when layout is ready; never spin the dispatcher.
                        if (lw < 10 || rw < 10) return;
                        waterThumb.Width = isClassic ? rw : lw;
                        waterThumb.TranslationTransition = animate && animationSettings.AnimationsEnabled ? waterThumbSlide : null;
                        waterThumb.Translation = new System.Numerics.Vector3(isClassic ? (float)(lw + 2.0) : 0f, 0f, 0f);
                    }
                    btnWaterNew.Btn.Click += async (_, __) => { try { await privacy.WriteAsync(writer => writer.SetKoi3DWaterStyle(0)); if (!windowClosed) SyncWaterStyleCapsule(privacy.Koi3DWaterStyle, animate: true); } catch (Exception _shopEx) when (FeatureFaultBoundary.IsRecoverable(_shopEx)) { if (!windowClosed) SetNotice("保存失败，请稍后重试。"); } };
                    btnWaterClassic.Btn.Click += async (_, __) => { try { await privacy.WriteAsync(writer => writer.SetKoi3DWaterStyle(1)); if (!windowClosed) SyncWaterStyleCapsule(privacy.Koi3DWaterStyle, animate: true); } catch (Exception _shopEx) when (FeatureFaultBoundary.IsRecoverable(_shopEx)) { if (!windowClosed) SetNotice("保存失败，请稍后重试。"); } };
                    waterPanel.Loaded += (_, __) => SyncWaterStyleCapsule(privacy.Koi3DWaterStyle, animate: false);
                    btnWaterNew.Btn.SizeChanged += (_, __) => SyncWaterStyleCapsule(privacy.Koi3DWaterStyle, animate: false);
                    btnWaterClassic.Btn.SizeChanged += (_, __) => SyncWaterStyleCapsule(privacy.Koi3DWaterStyle, animate: false);
                    SyncWaterStyleCapsule(privacy.Koi3DWaterStyle, animate: false);
                }
                AddSlider(descriptor.OpacityLabel, descriptor.MinOpacity, 100, 1, Math.Clamp(value.Opacity, descriptor.MinOpacity, 100), v => v.ToString("0", CultureInfo.InvariantCulture) + "%", (p, n) => p with { Opacity = (int)n });
                if (descriptor.HasWindSlider)
                {
                    AddSlider("风力", -1.5, 1.5, .1, value.Wind,
                        v => Math.Abs(v) < 0.05 ? "无风" : (v < 0 ? $"左 {Math.Abs(v):0.0}" : $"右 {v:0.0}"),
                        (p, n) => p with { Wind = n });
                }
                resetCurrentEffect = async () =>
                {
                    paramSaveTimer?.Stop();
                    pendingParamEffect = 0;
                    pendingParamValue = null;
                    try
                    {
                        await privacy.WriteAsync(writer =>
                        {
                            writer.SetEffectParameters(effect, OffWorkWidget.EffectParameters.GetDefaults(effect));
                            if (effect == 23) { writer.SetKoi3DWaterStyle(0); writer.SetKoi3DHungryInteractionEnabled(true); writer.SetKoi3DHungryFollowHours(4); }
                            if (effect == 25) { writer.SetEarthTextureQuality(0); writer.SetEarthRealSolarSync(false); }
                        });
                        if (windowClosed || displayedEffect != effect) return;
                        displayedEffect = -1;
                        RefreshParameters(effect);
                    }
                    catch (Exception _shopEx) when (FeatureFaultBoundary.IsRecoverable(_shopEx)) { if (!windowClosed) SetNotice("保存失败，请稍后重试。"); }
                };
                var paramCard = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    Padding = new Thickness(0, 2, 0, 2),
                    Child = paramStack
                };
                parameterPanel.Children.Add(paramCard);
            }
            int selectedIndex = Math.Max(0, Array.FindIndex(effects, e => e.Id == privacy.SelectedEffect));
            var statusGreenBg = new SolidColorBrush(Windows.UI.Color.FromArgb(36, 34, 197, 94));
            var statusGreenFg = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 22, 138, 68));
            var statusBlueBg = new SolidColorBrush(Windows.UI.Color.FromArgb(32, 10, 132, 255));
            var unlockWhiteFg = new SolidColorBrush(Microsoft.UI.Colors.White);
            var statusPill = new Border
            {
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(9, 3, 9, 3),
                VerticalAlignment = VerticalAlignment.Center,
                Child = activeLabel
            };

            var action = new Button
            {
                Height = 36, MinWidth = 0, Padding = new Thickness(12, 0, 12, 0),
                CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(0),
                FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.Normal,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            action.Resources.SetResource("ButtonForegroundDisabled", subInkBrush);
            action.Resources.SetResource("ButtonBackgroundDisabled", timeHoverBrush);
            // Keep template resources stable while the live button changes state.
            // Replacing resource entries during rapid previews invalidates WinUI's
            // active resource lookups; update the existing brushes instead.
            var unlockHoverBrush = new SolidColorBrush();
            var unlockPressedBrush = new SolidColorBrush();
            var unlockForegroundBrush = new SolidColorBrush();
            action.Resources.SetResource("ButtonBackgroundPointerOver", unlockHoverBrush);
            action.Resources.SetResource("ButtonBackgroundPressed", unlockPressedBrush);
            action.Resources.SetResource("ButtonForegroundPointerOver", unlockForegroundBrush);
            action.Resources.SetResource("ButtonForegroundPressed", unlockForegroundBrush);

            var unlockInner = new StackPanel { Spacing = 0 };
            unlockInner.Children.Add(new Border { Height = 1, Background = dividerBrush, Margin = new Thickness(0, 6, 0, 8) });
            unlockInner.Children.Add(action);
            bool unlockShown = false;
            var unlockRevealHost = new Border
            {
                Child = unlockInner,
                Visibility = Visibility.Collapsed,
                Opacity = 0,
                IsHitTestVisible = false
            };
            var unlockClip = new RectangleGeometry();
            var unlockClock = new Stopwatch();
            bool unlockAnimating = false;
            double unlockFromH = 0, unlockTargetH = 0, unlockCurH = 0, unlockFromOp = 0;

            void FinishUnlockReveal()
            {
                if (unlockAnimating) { CompositionTarget.Rendering -= AnimateUnlockReveal; unlockAnimating = false; }
                unlockClock.Stop();
                unlockRevealHost.Clip = null;
                unlockRevealHost.Height = double.NaN;
                unlockRevealHost.Opacity = unlockShown ? 1 : 0;
                unlockRevealHost.Visibility = unlockShown ? Visibility.Visible : Visibility.Collapsed;
                unlockRevealHost.IsHitTestVisible = unlockShown;
                unlockCurH = unlockShown ? unlockRevealHost.ActualHeight : 0;
            }
            void AnimateUnlockReveal(object? s, object e)
            {
                if (windowClosed) { FinishUnlockReveal(); return; }
                double t = Math.Clamp(unlockClock.Elapsed.TotalMilliseconds / 220.0, 0, 1);
                double eased = 1 - Math.Pow(1 - t, 3);
                unlockCurH = unlockFromH + (unlockTargetH - unlockFromH) * eased;
                unlockRevealHost.Height = Math.Max(0, unlockCurH);
                unlockRevealHost.Opacity = unlockFromOp + ((unlockShown ? 1.0 : 0.0) - unlockFromOp) * eased;
                unlockClip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, unlockRevealHost.ActualWidth), Math.Max(0, unlockCurH));
                unlockRevealHost.Clip = unlockClip;
                if (t >= 1) FinishUnlockReveal();
            }
            void SetUnlockReveal(bool show, bool animate)
            {
                if (unlockShown == show && !unlockAnimating) return;
                unlockShown = show;
                unlockFromH = unlockAnimating ? unlockCurH : (unlockRevealHost.Visibility == Visibility.Collapsed ? 0 : unlockRevealHost.ActualHeight);
                unlockFromOp = unlockRevealHost.Visibility == Visibility.Collapsed ? 0 : unlockRevealHost.Opacity;
                if (show)
                {
                    unlockRevealHost.Visibility = Visibility.Visible;
                    unlockRevealHost.Height = double.NaN;
                    double w = details.ActualWidth > 24 ? details.ActualWidth - 24 : 280;
                    unlockInner.Measure(new Windows.Foundation.Size(w, double.PositiveInfinity));
                    unlockTargetH = Math.Max(50.0, unlockInner.DesiredSize.Height);
                }
                else
                {
                    unlockTargetH = 0;
                }
                unlockRevealHost.IsHitTestVisible = show;
                if (!animate || !root.IsLoaded || !animationSettings.AnimationsEnabled) { FinishUnlockReveal(); return; }
                unlockRevealHost.Height = Math.Max(0, unlockFromH);
                unlockClock.Restart();
                if (!unlockAnimating) { unlockAnimating = true; CompositionTarget.Rendering += AnimateUnlockReveal; }
                AnimateUnlockReveal(null, null!);
            }

            int selectionRevision = 0;
            var chooser = BuildShopEffectSelector(effects, selectedIndex, async index =>
            {
                if (windowClosed) return;
                int rev = ++selectionRevision;
                selectedIndex = index;
                int effect = effects[index].Id;
                try
                {
                    if (privacy.EffectUnlocked(effect))
                    {
                        try
                        {
                            if (privacy.SelectedEffect != effect) await privacy.WriteAsync(writer => writer.SelectEffect(effect));
                            if (windowClosed || rev != selectionRevision || selectedIndex != index) return;
                            syncIdleEmptyWarning?.Invoke();
                            bridge.PreviewShopEffect(null);
                            SetNotice("");
                        }
                        catch (Exception _shopEx) when (FeatureFaultBoundary.IsRecoverable(_shopEx))
                        {
                            if (windowClosed || rev != selectionRevision || selectedIndex != index) return;
                            bridge.PreviewShopEffect(effect == privacy.SelectedEffect ? null : effect);
                            SetNotice("保存失败，请稍后重试。");
                        }
                    }
                    else
                    {
                        bridge.PreviewShopEffect(effect);
                        SetNotice("");
                    }
                    if (!windowClosed && rev == selectionRevision) RefreshEffects();
                }
                catch (Exception _shopEx) when (FeatureFaultBoundary.IsRecoverable(_shopEx))
                {
                    if (!windowClosed && rev == selectionRevision) SetNotice("切换特效失败，请稍后重试。");
                }
            });

            var topRow = new Grid { ColumnSpacing = 8 };
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            topRow.Children.Add(chooser);
            Grid.SetColumn(statusPill, 1); topRow.Children.Add(statusPill);

            var shopSubCardStack = new StackPanel { Spacing = 0 };
            shopSubCardStack.Children.Add(topRow);
            shopSubCardStack.Children.Add(unlockRevealHost);
            shopSubCardStack.Children.Add(parameterHost);
            var shopSubCard = new Border
            {
                CornerRadius = new CornerRadius(12),
                Background = inputBackgroundBrush,
                Padding = new Thickness(12, 8, 12, 8),
                Child = shopSubCardStack
            };
            details.Children.Add(shopSubCard);

            // Only shown when Windows system "Animation effects" is disabled; zero footprint otherwise.
            var animHintGrid = new Grid { ColumnSpacing = 8 };
            animHintGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            animHintGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            animHintGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var animHintIcon = new FontIcon
            {
                Glyph = "\uE946", FontSize = 12,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                Foreground = subInkBrush, VerticalAlignment = VerticalAlignment.Center,
                IsTextScaleFactorEnabled = false
            };
            var animHintText = new TextBlock
            {
                Text = "系统已关闭「动画效果」，特效预览与动态效果已暂停",
                FontSize = 11.5, Foreground = subInkBrush,
                TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
                IsTextScaleFactorEnabled = false
            };
            var animHintBtn = new Button
            {
                Content = "去开启", Height = 24, MinWidth = 0, Padding = new Thickness(10, 0, 10, 0),
                CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(0),
                FontSize = 11.5, Background = timeHoverBrush, Foreground = inkBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            animHintBtn.Resources.SetResource("ButtonBackgroundPointerOver", timePressedBrush);
            animHintBtn.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
            animHintBtn.Resources.SetResource("ButtonForegroundPointerOver", inkBrush);
            animHintBtn.Resources.SetResource("ButtonForegroundPressed", inkBrush);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(animHintBtn, "前往 Windows 视觉效果设置开启动画效果");
            animHintBtn.Click += async (_, __) =>
            {
                if (windowClosed) return;
                try
                {
                    await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:easeofaccess-visualeffects"));
                }
                catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex))
                {
                    if (!windowClosed) SetNotice("请手动打开 Windows「设置 → 辅助功能 → 视觉效果」开启「动画效果」。");
                }
            };
            Grid.SetColumn(animHintIcon, 0); animHintGrid.Children.Add(animHintIcon);
            Grid.SetColumn(animHintText, 1); animHintGrid.Children.Add(animHintText);
            Grid.SetColumn(animHintBtn, 2); animHintGrid.Children.Add(animHintBtn);
            animationsDisabledBanner = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = inputBackgroundBrush,
                Padding = new Thickness(10, 7, 8, 7),
                Child = animHintGrid,
                Visibility = Visibility.Collapsed
            };
            void SyncAnimationsBanner()
            {
                if (windowClosed || animationsDisabledBanner == null) return;
                bool enabled = true;
                try { enabled = animationSettings.AnimationsEnabled; } catch { }
                animationsDisabledBanner.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
            }
            details.Children.Add(animationsDisabledBanner);
            details.Children.Add(notice);

            void SyncShopDynamicState(bool animateUnlock)
            {
                SyncAnimationsBanner();
                int selected = privacy.SelectedEffect;
                int selIdx = Math.Max(0, Array.FindIndex(effects, e => e.Id == selected));
                int browsing = effects[selectedIndex].Id;
                bool active = browsing == selected;
                bool unlocked = privacy.EffectUnlocked(browsing);
                long coins = 0;
                try { coins = privacy.CoinBalance; }
                catch (IOException ex) { Debug.WriteLine("无法读取金币余额：" + ex.Message); }

                if (shopSummaryText != null)
                    shopSummaryText.Text = $"可用 {coins.ToString("N0", CultureInfo.InvariantCulture)} 金币 · {effects[selIdx].Name}";

                bool darkTheme = root.ActualTheme == ElementTheme.Dark;
                statusGreenFg.Color = darkTheme
                    ? Windows.UI.Color.FromArgb(255, 74, 222, 128)
                    : Windows.UI.Color.FromArgb(255, 22, 138, 68);

                if (unlocked)
                {
                    activeLabel.Text = "使用中";
                    activeLabel.Foreground = statusGreenFg;
                    statusPill.Background = statusGreenBg;
                    SetUnlockReveal(false, animateUnlock);
                }
                else
                {
                    int price = OffWorkWidget.PrivacyStore.EffectPrice(browsing);
                    long deficit = Math.Max(0, price - coins);
                    bool canAfford = deficit == 0;
                    activeLabel.Text = "预览中";
                    activeLabel.Foreground = subInkBrush;
                    statusPill.Background = timeHoverBrush;
                    string priceText = price.ToString("N0", CultureInfo.InvariantCulture);
                    if (canAfford)
                    {
                        action.Content = $"{priceText} 金币解锁";
                        action.IsEnabled = true;
                        action.Background = footerSaveBgBrush;
                        action.Foreground = footerSaveFgBrush;
                        unlockHoverBrush.Color = footerSaveHoverBrush.Color;
                        unlockPressedBrush.Color = footerSavePressedBrush.Color;
                        unlockForegroundBrush.Color = footerSaveFgBrush.Color;
                    }
                    else
                    {
                        action.Content = $"{priceText} 金币解锁（还差 {deficit.ToString("N0", CultureInfo.InvariantCulture)}）";
                        action.IsEnabled = false;
                        action.Background = timeHoverBrush;
                        action.Foreground = subInkBrush;
                        unlockHoverBrush.Color = timeHoverBrush.Color;
                        unlockPressedBrush.Color = timeHoverBrush.Color;
                        unlockForegroundBrush.Color = subInkBrush.Color;
                    }
                    SetUnlockReveal(true, animateUnlock);
                }
            }

            action.Click += async (_, __) =>
            {
                if (windowClosed || shopActionPending) return;
                shopActionPending = true;
                int targetIndex = selectedIndex;
                int rev = ++selectionRevision;
                var effect = effects[targetIndex];
                try
                {
                    if (!privacy.EffectUnlocked(effect.Id))
                    {
                        bool unlocked = await privacy.WriteAsync(writer =>
                        {
                            if (!writer.UnlockEffect(effect.Id)) return false;
                            writer.SelectEffect(effect.Id);
                            return true;
                        }, OffWorkWidget.PrivacyStore.Changes.Balance | OffWorkWidget.PrivacyStore.Changes.Unlocks | OffWorkWidget.PrivacyStore.Changes.Parameters);
                        if (windowClosed) return;
                        if (!unlocked) { SetNotice("金币不足，继续收集金币吧。"); return; }
                        if (rev == selectionRevision && selectedIndex == targetIndex)
                            bridge.PreviewShopEffect(null);
                        SetNotice(effect.Name + "已解锁并使用。");
                    }
                    else
                    {
                        await privacy.WriteAsync(writer => writer.SelectEffect(effect.Id));
                        if (windowClosed) return;
                        if (rev == selectionRevision && selectedIndex == targetIndex)
                            bridge.PreviewShopEffect(null);
                        SetNotice("");
                    }
                    RefreshEffects();
                }
                catch (Exception _shopEx) when (FeatureFaultBoundary.IsRecoverable(_shopEx)) { if (!windowClosed) SetNotice("保存失败，请稍后重试。"); }
                finally { shopActionPending = false; }
            };
            void RefreshBalance()
            {
                void Apply()
                {
                    if (windowClosed) return;
                    SyncShopDynamicState(animateUnlock: true);
                }
                if (DispatcherQueue.HasThreadAccess) Apply();
                else DispatcherQueue.TryEnqueue(Apply);
            }
            void RefreshEffects()
            {
                SyncShopDynamicState(animateUnlock: true);
                int selected = privacy.SelectedEffect;
                int browsing = effects[selectedIndex].Id;
                bool active = browsing == selected;
                if (active && selected != 0) RefreshParameters(selected);
                ShowParameters(active && selected != 0);
            }
            refreshEffectShop = () => { SyncShopDynamicState(animateUnlock: false); RefreshEffects(); };
            void OnShopThemeChanged(FrameworkElement s, object e) { if (!windowClosed) SyncShopDynamicState(animateUnlock: false); }
            void OnAnimationsEnabledChanged(Windows.UI.ViewManagement.UISettings sender, Windows.UI.ViewManagement.UISettingsAnimationsEnabledChangedEventArgs args)
            {
                if (windowClosed) return;
                DispatcherQueue.TryEnqueue(SyncAnimationsBanner);
            }
            void OnShopWindowActivated(object sender, WindowActivatedEventArgs args)
            {
                if (!windowClosed && args.WindowActivationState != WindowActivationState.Deactivated)
                    SyncAnimationsBanner();
            }
            root.ActualThemeChanged += OnShopThemeChanged;
            animationSettings.AnimationsEnabledChanged += OnAnimationsEnabledChanged;
            Activated += OnShopWindowActivated;
            Closed += (_, __) =>
            {
                root.ActualThemeChanged -= OnShopThemeChanged;
                animationSettings.AnimationsEnabledChanged -= OnAnimationsEnabledChanged;
                Activated -= OnShopWindowActivated;
                if (unlockAnimating) { CompositionTarget.Rendering -= AnimateUnlockReveal; unlockAnimating = false; }
                unlockClock.Stop();
            };


            void OnKoiGrowthUpdated()
            {
                if (windowClosed || displayedEffect != 23 || syncKoiGrowthRow == null) return;
                void Apply() { if (!windowClosed && displayedEffect == 23) syncKoiGrowthRow?.Invoke(); }
                if (DispatcherQueue.HasThreadAccess) Apply();
                else DispatcherQueue.TryEnqueue(Apply);
            }
            privacy.BalanceChanged += RefreshBalance;
            privacy.EffectParametersChanged += OnKoiGrowthUpdated;
            Closed += (_, __) =>
            {
                privacy.BalanceChanged -= RefreshBalance;
                privacy.EffectParametersChanged -= OnKoiGrowthUpdated;
            };
            return details;
        }

    }
}
