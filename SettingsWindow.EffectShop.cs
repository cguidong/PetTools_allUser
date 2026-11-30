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
            bool koiMutationPending = false;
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
                double dt = revealClock.Elapsed.TotalSeconds;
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
            Action? syncKoiGrowthRow = null;
            Action<int>? syncSinglePondVariant = null;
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
            Closed += (_, __) => FlushPendingEffectParameters();
            void RefreshParameters(int effect)
            {
                if (effect == displayedEffect) return;
                FlushPendingEffectParameters();
                displayedEffect = effect;
                if (parameterTitleBlock != null)
                {
                    parameterTitleBlock.Text = effect switch
                    {
                        23 => "锦鲤设置",
                        25 => "地球设置",
                        26 => "月球设置",
                        _ => "特效设置"
                    };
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
                (Border Host, Action<bool, bool> SetShown) CreateKoiRowReveal(FrameworkElement inner, bool initialShow)
                {
                    bool shown = initialShow;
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
                        host.Clip = null;
                        host.Height = double.NaN;
                        host.Opacity = shown ? 1 : 0;
                        host.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
                        host.IsHitTestVisible = shown;
                        curH = shown ? host.ActualHeight : 0;
                    }
                    void Step(object? s, object e)
                    {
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
                    Closed += (_, __) => { if (anim) { CompositionTarget.Rendering -= Step; anim = false; } clock.Stop(); };
                    return (host, SetShown);
                }

                if (effect is not (9 or 23 or 25 or 26))
                {
                    var (minCount, maxCount) = OffWorkWidget.EffectParameters.GetCountRange(effect);
                    AddSlider("数量", minCount, maxCount, 1, Math.Clamp(value.Count, minCount, maxCount), v => v.ToString("0", CultureInfo.InvariantCulture), (p, n) => p with { Count = (int)n });
                }
                if (effect != 23)
                    AddSlider("速度", .3, 2.2, .1, value.Speed, v => v.ToString("0.0", CultureInfo.InvariantCulture) + "×", (p, n) => p with { Speed = n });
                if (effect == 23)
                {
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
                            ToolTipService.SetToolTip(variantBtns[vi], new ToolTip
                            {
                                Content = BuildKoiPreviewTooltip(vi, unlocked),
                                CornerRadius = new CornerRadius(12),
                                Padding = new Thickness(8, 7, 8, 7)
                            });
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

                            var viewRow = new Grid { ColumnSpacing = 6, OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(180) } };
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

                            var editRow = new Grid { ColumnSpacing = 5, OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(180) } };
                            editRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                            editRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                            editRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                            editRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                            var tb = MakeKoiNameBox(savedName, "起个名字（最多8字）", inputSolidBg, 30, 11.5);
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
                            var renameBar = new Grid { ColumnSpacing = 5, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed, Opacity = 0, OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(160) } };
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
                                try
                                {
                                    string name = nameBox.Text;
                                    bool saved = await privacy.WriteAsync(writer => writer.SetKoi3DBreedingFishName(capturedIdx, name));
                                    if (windowClosed) return;
                                    if (saved)
                                        syncKoiGrowthRow?.Invoke();
                                    curFishName = (nameBox.Text ?? "").Trim();
                                    if (curFishName.Length > 8) curFishName = curFishName.Substring(0, 8);
                                    SyncFishTexts();
                                    SetCardEditing(false);
                                }
                                catch (Exception _shopEx) when (FeatureFaultBoundary.IsRecoverable(_shopEx)) { if (!windowClosed) SetNotice("保存失败，请稍后重试。"); }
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
                        if (!privacy.Koi3DBreedingEnabled) return;
                        try
                        {
                            await privacy.WriteAsync(writer => writer.SetKoi3DBreedingEnabled(false));
                            if (windowClosed) return;
                            SyncKoiGrowthRowCore(animateMode: true);
                            if (pondInlineExpanded) SetPondInlineExpanded(true, animate: true);
                        }
                        catch (Exception _shopEx) when (FeatureFaultBoundary.IsRecoverable(_shopEx)) { if (!windowClosed) SetNotice("保存失败，请稍后重试。"); }
                    };
                    btnBreed.Btn.Click += async (_, __) =>
                    {
                        if (privacy.Koi3DBreedingEnabled) return;
                        try
                        {
                            await privacy.WriteAsync(writer => writer.SetKoi3DBreedingEnabled(true));
                            if (windowClosed) return;
                            SyncKoiGrowthRowCore(animateMode: true);
                            if (pondInlineExpanded) SetPondInlineExpanded(true, animate: true);
                        }
                        catch (Exception _shopEx) when (FeatureFaultBoundary.IsRecoverable(_shopEx)) { if (!windowClosed) SetNotice("保存失败，请稍后重试。"); }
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
                if (effect is not (9 or 23))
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
                AddSlider(effect == 23 ? "水体浓度" : "透明度", effect == 23 ? 0 : 20, 100, 1, Math.Clamp(value.Opacity, effect == 23 ? 0 : 20, 100), v => v.ToString("0", CultureInfo.InvariantCulture) + "%", (p, n) => p with { Opacity = (int)n });
                if (effect is not (1 or 2 or 9 or 11 or 12 or 13 or 16 or 17 or 19 or 20 or 22 or 23 or 25 or 26))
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

            var chooser = BuildShopEffectSelector(effects, selectedIndex, async index =>
            {
                if (windowClosed) return;
                selectedIndex = index;
                int effect = effects[index].Id;
                try
                {
                    if (privacy.EffectUnlocked(effect))
                    {
                        try
                        {
                            if (privacy.SelectedEffect != effect) await privacy.WriteAsync(writer => writer.SelectEffect(effect));
                            if (windowClosed || selectedIndex != index) return;
                            bridge.PreviewShopEffect(null);
                            SetNotice("");
                        }
                        catch (Exception _shopEx) when (FeatureFaultBoundary.IsRecoverable(_shopEx))
                        {
                            if (windowClosed || selectedIndex != index) return;
                            bridge.PreviewShopEffect(effect == privacy.SelectedEffect ? null : effect);
                            SetNotice("保存失败，请稍后重试。");
                        }
                    }
                    else
                    {
                        bridge.PreviewShopEffect(effect);
                        SetNotice("");
                    }
                    if (!windowClosed) RefreshEffects();
                }
                catch (Exception _shopEx) when (FeatureFaultBoundary.IsRecoverable(_shopEx))
                {
                    if (!windowClosed) SetNotice("切换特效失败，请稍后重试。");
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
                var effect = effects[selectedIndex];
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
                        bridge.PreviewShopEffect(null);
                        SetNotice(effect.Name + "已解锁并使用。");
                    }
                    else
                    {
                        await privacy.WriteAsync(writer => writer.SelectEffect(effect.Id));
                        if (windowClosed) return;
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

        FrameworkElement BuildShopEffectSelector(ShopEffectOption[] effects, int selectedIndex, Action<int> choose)
        {
            const double rowHeight = 36;
            int count = effects.Length;
            int Wrap(int index) => (index % count + count) % count;
            const double viewportHeight = rowHeight * 3;
            var thumbnail = new Image { Width = 32, Height = 26, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
            var name = new TextBlock { FontSize = 13, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center };
            var arrow = CreateChevron();
            var animateSelectorChevron = CreateChevronAnimation(arrow);
            var selectorContent = new Grid { ColumnSpacing = 6 };
            selectorContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            selectorContent.ColumnDefinitions.Add(new ColumnDefinition());
            selectorContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            selectorContent.Children.Add(thumbnail);
            Grid.SetColumn(name, 1); selectorContent.Children.Add(name);
            var selectorTransparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            var selector = new Button
            {
                Height = 36, MinWidth = 0, Padding = new Thickness(2, 0, 2, 0), CornerRadius = new CornerRadius(8),
                Background = selectorTransparent, BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = selectorContent
            };
            selector.Resources.SetResource("ButtonBackgroundPointerOver", selectorTransparent);
            selector.Resources.SetResource("ButtonBackgroundPressed", selectorTransparent);
            var selectorArrowSurface = CreateChevronSurface(selector, arrow);
            Grid.SetColumn(selectorArrowSurface, 2); selectorContent.Children.Add(selectorArrowSurface);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(selector, "选择背景特效");

            var wheelRowsTransform = new TranslateTransform();
            var wheelRows = new StackPanel
            {
                Padding = new Thickness(0, rowHeight, 0, rowHeight),
                VerticalAlignment = VerticalAlignment.Top,
                UseLayoutRounding = false,
                RenderTransform = wheelRowsTransform
            };
            var viewerClip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, 320, viewportHeight) };
            var viewerHost = new Grid
            {
                Height = viewportHeight,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Clip = viewerClip,
                UseLayoutRounding = false
            };
            viewerHost.Children.Add(wheelRows);
            viewerHost.SizeChanged += (_, __) =>
                viewerClip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, viewerHost.ActualWidth), viewportHeight);
            var viewer = new ContentControl
            {
                Height = viewportHeight,
                IsTabStop = true,
                UseSystemFocusVisuals = false,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch,
                UseLayoutRounding = false,
                Content = viewerHost
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(viewer, "背景特效滚轮");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(viewer, "滚动或使用上下方向键选择特效，点击或按回车关闭");
            var selectionBand = new Border
            {
                Height = rowHeight, CornerRadius = new CornerRadius(rowHeight / 2), IsHitTestVisible = false,
                VerticalAlignment = VerticalAlignment.Center
            };
            var wheelContent = new Grid();
            wheelContent.Children.Add(selectionBand);
            wheelContent.Children.Add(viewer);
            var surfaceScale = new CompositeTransform();
            var surface = new Border
            {
                Height = viewportHeight + 8, Padding = new Thickness(4, 4, 4, 4),
                CornerRadius = new CornerRadius(18), BorderThickness = new Thickness(0),
                Shadow = new ThemeShadow(), Translation = new System.Numerics.Vector3(0, 0, 24),
                RenderTransform = surfaceScale, RenderTransformOrigin = new Windows.Foundation.Point(.5, .5),
                Child = wheelContent
            };
            Storyboard? surfaceOpenStory = null;
            var overlay = new Canvas { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            overlay.Children.Add(surface);
            Canvas.SetZIndex(overlay, 100);
            void PositionOverlay()
            {
                if (windowClosed || selector.XamlRoot == null || windowContent.XamlRoot == null) return;
                try
                {
                    var at = selector.TransformToVisual(windowContent).TransformPoint(new Windows.Foundation.Point());
                    double targetWidth = Math.Max(184, selector.ActualWidth);
                    double targetLeft = at.X;
                    double targetTop = at.Y + (selector.ActualHeight - surface.Height) / 2;
                    if (double.IsNaN(surface.Width) || Math.Abs(surface.Width - targetWidth) > 0.5)
                        surface.Width = targetWidth;
                    double currentLeft = Canvas.GetLeft(surface);
                    if (double.IsNaN(currentLeft) || Math.Abs(currentLeft - targetLeft) > 0.5)
                        Canvas.SetLeft(surface, targetLeft);
                    double currentTop = Canvas.GetTop(surface);
                    if (double.IsNaN(currentTop) || Math.Abs(currentTop - targetTop) > 0.5)
                        Canvas.SetTop(surface, targetTop);
                }
                catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex))
                { }
            }

            var rowButtons = new List<Button>(effects.Length);
            var iconTransforms = new List<ScaleTransform>(effects.Length);
            var rowLockBadges = new List<(int EffectId, FrameworkElement Badge)>(effects.Length * 3);
            bool ready = false, springing = false;
            double position = selectedIndex, goal = selectedIndex, velocity = 0;
            long lastTick = 0;
            int wheelDelta = 0, previousFirst = 0, previousLast = -1;

            void ShowSelection()
            {
                thumbnail.Source = effects[selectedIndex].Thumbnail;
                name.Text = effects[selectedIndex].Name;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(selector, name.Text);
            }
            ShowSelection();

            int committedIndex = selectedIndex;
            var commitTimer = DispatcherQueue.CreateTimer();
            commitTimer.IsRepeating = false;
            void ScheduleCommit(bool immediate = false)
            {
                commitTimer.Stop();
                if (windowClosed || selectedIndex == committedIndex) return;
                commitTimer.Interval = TimeSpan.FromMilliseconds(immediate ? 1 : 110);
                commitTimer.Start();
            }
            void CommitSelection()
            {
                commitTimer.Stop();
                if (windowClosed || selectedIndex == committedIndex) return;
                // Rendering must only move the wheel. Rebuilding parameter controls (and
                // switching renderers) inside Rendering can re-enter WinUI layout/input.
                // Wait for the wheel to settle and commit on a separate dispatcher turn.
                if (springing) { ScheduleCommit(); return; }
                committedIndex = selectedIndex;
                choose(selectedIndex);
            }
            commitTimer.Tick += (_, __) => CommitSelection();
            Closed += (_, __) => commitTimer.Stop();

            void SelectIndex(int index, bool immediate = false)
            {
                if (index == selectedIndex)
                {
                    if (immediate) ScheduleCommit(immediate: true);
                    return;
                }
                selectedIndex = index;
                ShowSelection();
                ScheduleCommit(immediate);
            }

            void UpdateWheel(double offset)
            {
                wheelRowsTransform.Y = -offset * rowHeight;
                for (int index = previousFirst; index <= previousLast; index++)
                {
                    rowButtons[index].Opacity = 0;
                    iconTransforms[index].ScaleX = iconTransforms[index].ScaleY = 1;
                }
                int first = Math.Max(0, (int)Math.Floor(offset) - 3);
                int last = Math.Min(rowButtons.Count - 1, (int)Math.Ceiling(offset) + 3);
                for (int index = first; index <= last; index++)
                {
                    double distance = Math.Abs(index - offset);
                    rowButtons[index].Opacity = WheelRowOpacity(distance);
                    double proximity = Math.Max(0, 1 - distance);
                    double scale = 1 + (SelectedIconScale - 1) * proximity * proximity * (3 - 2 * proximity);
                    iconTransforms[index].ScaleX = iconTransforms[index].ScaleY = scale;
                }
                previousFirst = first; previousLast = last;
                SelectIndex(Wrap((int)Math.Round(offset, MidpointRounding.AwayFromZero)));
            }

            void StopMotion()
            {
                if (springing)
                {
                    springing = false;
                    CompositionTarget.Rendering -= MoveWheel;
                }
                velocity = 0;
                ScheduleCommit(immediate: true);
            }

            void RecenterShop()
            {
                if (position < count * 0.5) { position += count; goal += count; }
                else if (position >= count * 2.5) { position -= count; goal -= count; }
            }

            void MoveWheel(object? sender, object args)
            {
                if (!springing) return;
                if (windowClosed || !ready) { StopMotion(); return; }
                long now = Stopwatch.GetTimestamp();
                double dt = Math.Clamp((now - lastTick) / (double)Stopwatch.Frequency, 0.001, 0.05);
                lastTick = now;
                const double rate = 16;
                double offset = position - goal, slope = velocity + rate * offset;
                double decay = Math.Exp(-rate * dt);
                position = goal + (offset + slope * dt) * decay;
                velocity = (velocity - rate * slope * dt) * decay;
                RecenterShop();
                if (!animationSettings.AnimationsEnabled || (Math.Abs(position - goal) < .002 && Math.Abs(velocity) < .02))
                {
                    position = goal = count + Wrap((int)Math.Round(goal));
                    UpdateWheel(position);
                    StopMotion();
                    return;
                }
                UpdateWheel(position);
            }

            void MoveTo(int index)
            {
                RecenterShop();
                goal = Math.Clamp(index, 0, count * 3 - 1);
                if (!animationSettings.AnimationsEnabled)
                {
                    position = goal = count + Wrap((int)goal);
                    UpdateWheel(position);
                    return;
                }
                if (springing) return;
                if (Math.Abs(position - goal) < .002)
                {
                    position = goal = count + Wrap(index);
                    UpdateWheel(position);
                    return;
                }
                springing = true;
                lastTick = Stopwatch.GetTimestamp();
                CompositionTarget.Rendering += MoveWheel;
            }

            void OnWheel(object sender, PointerRoutedEventArgs e)
            {
                if (e.Handled || !ready) return;
                var wheel = e.GetCurrentPoint(viewer).Properties;
                if (wheel.IsHorizontalMouseWheel) return;
                e.Handled = true;
                wheelDelta += wheel.MouseWheelDelta;
                int steps = wheelDelta / 120;
                wheelDelta %= 120;
                if (steps != 0) MoveTo((springing ? (int)Math.Round(goal) : (int)Math.Round(position)) - steps);
            }

            // The fixed center band supplies the wheel's only row background.
            var wheelRowTemplate = (ControlTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load("""
                <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="Button">
                    <ContentPresenter Background="Transparent" Content="{TemplateBinding Content}"
                                      Padding="{TemplateBinding Padding}"
                                      HorizontalContentAlignment="{TemplateBinding HorizontalContentAlignment}"
                                      VerticalContentAlignment="Center" />
                </ControlTemplate>
                """);
            for (int index = 0; index < count * 3; index++)
            {
                int rowIndex = Wrap(index);
                var scale = new ScaleTransform();
                var image = new Image
                {
                    Source = effects[rowIndex].Thumbnail, Width = 25, Height = 20, Stretch = Stretch.Uniform,
                    RenderTransform = scale, RenderTransformOrigin = new Windows.Foundation.Point(.5, .5),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                };
                var icon = new Grid { Width = 36, Height = 30 };
                icon.Children.Add(image);
                var content = new Grid { ColumnSpacing = 4 };
                content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                content.ColumnDefinitions.Add(new ColumnDefinition());
                content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                content.Children.Add(icon);
                var rowTitle = new TextBlock
                {
                    Text = effects[rowIndex].Name, FontSize = 13, Foreground = inkBrush,
                    VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
                };
                Grid.SetColumn(rowTitle, 1);
                content.Children.Add(rowTitle);
                var lockBadge = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(4, 0, 8, 0), Opacity = .65,
                    Visibility = privacy.EffectUnlocked(effects[rowIndex].Id) ? Visibility.Collapsed : Visibility.Visible
                };
                lockBadge.Children.Add(new FontIcon { Glyph = "\uE72E", FontSize = 10, Foreground = subInkBrush, VerticalAlignment = VerticalAlignment.Center });
                if (effects[rowIndex].Id > 0)
                    lockBadge.Children.Add(new TextBlock
                    {
                        Text = OffWorkWidget.PrivacyStore.EffectPrice(effects[rowIndex].Id).ToString(CultureInfo.InvariantCulture),
                        FontSize = 11, Foreground = subInkBrush, VerticalAlignment = VerticalAlignment.Center
                    });
                Grid.SetColumn(lockBadge, 2);
                content.Children.Add(lockBadge);
                rowLockBadges.Add((effects[rowIndex].Id, lockBadge));
                var item = new Button
                {
                    Height = rowHeight, Template = wheelRowTemplate, HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(3, 0, 0, 0), IsTabStop = false,
                    Opacity = 0, Content = content
                };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, effects[rowIndex].Name);
                item.Click += (_, __) => { SelectIndex(rowIndex); CloseOverlay(); };
                item.PointerWheelChanged += OnWheel;
                rowButtons.Add(item);
                iconTransforms.Add(scale);
                wheelRows.Children.Add(item);
            }

            viewer.PointerWheelChanged += OnWheel;
            viewer.KeyDown += (_, args) =>
            {
                int step = args.Key == Windows.System.VirtualKey.Up ? -1 : args.Key == Windows.System.VirtualKey.Down ? 1 : 0;
                if (step != 0)
                {
                    MoveTo((springing ? (int)Math.Round(goal) : (int)Math.Round(position)) + step);
                    args.Handled = true;
                }
                else if (args.Key is Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Escape)
                {
                    CloseOverlay();
                    args.Handled = true;
                }
            };

            void CloseOverlay()
            {
                ready = false;
                animateSelectorChevron(false, true);
                wheelDelta = 0;
                StopMotion();
                windowContent.Children.Remove(overlay);
                if (!windowClosed) selector.Focus(FocusState.Programmatic);
            }
            overlay.PointerPressed += (_, args) =>
            {
                if (ReferenceEquals(args.OriginalSource, overlay)) { args.Handled = true; CloseOverlay(); }
            };
            selector.Click += (_, __) =>
            {
                if (windowContent.Children.Contains(overlay)) return;
                animateSelectorChevron(true, true);
                bool dark = root.ActualTheme == ElementTheme.Dark;
                surface.Background = new SolidColorBrush(WheelSurfaceColor(dark));
                surface.BorderBrush = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(46, 255, 255, 255) : Windows.UI.Color.FromArgb(30, 0, 0, 0));
                selectionBand.Background = WheelSelectionBrush(dark);
                surface.RequestedTheme = root.ActualTheme;
                foreach (var entry in rowLockBadges)
                    entry.Badge.Visibility = privacy.EffectUnlocked(entry.EffectId) ? Visibility.Collapsed : Visibility.Visible;
                windowContent.Children.Add(overlay);
                PositionOverlay();
                overlay.UpdateLayout();
                position = goal = count + selectedIndex;
                UpdateWheel(position);
                ready = true;
                surfaceOpenStory?.Stop();
                if (animationSettings.AnimationsEnabled)
                {
                    surface.Opacity = 0;
                    surfaceScale.ScaleX = surfaceScale.ScaleY = .94;
                    var story = new Storyboard();
                    var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                    var dur = new Duration(TimeSpan.FromMilliseconds(160));
                    var fade = new DoubleAnimation { From = 0, To = 1, Duration = dur, EasingFunction = ease };
                    var sx = new DoubleAnimation { From = .94, To = 1, Duration = dur, EasingFunction = ease };
                    var sy = new DoubleAnimation { From = .94, To = 1, Duration = dur, EasingFunction = ease };
                    Storyboard.SetTarget(fade, surface); Storyboard.SetTargetProperty(fade, "Opacity");
                    Storyboard.SetTarget(sx, surfaceScale); Storyboard.SetTargetProperty(sx, "ScaleX");
                    Storyboard.SetTarget(sy, surfaceScale); Storyboard.SetTargetProperty(sy, "ScaleY");
                    story.Children.Add(fade); story.Children.Add(sx); story.Children.Add(sy);
                    surfaceOpenStory = story;
                    story.Begin();
                }
                else
                {
                    surface.Opacity = 1;
                    surfaceScale.ScaleX = surfaceScale.ScaleY = 1;
                }
                viewer.Focus(FocusState.Programmatic);
            };
            overlay.LayoutUpdated += (_, __) => { if (ready && !windowClosed) PositionOverlay(); };
            Closed += (_, __) => { ready = false; StopMotion(); };
            return selector;
        }
    }
}
