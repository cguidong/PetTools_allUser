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
        FrameworkElement BuildAboutSection()
        {
            var summaryText = new TextBlock { FontSize = 12, Foreground = subInkBrush, TextTrimming = TextTrimming.CharacterEllipsis };
            var body = new StackPanel { Spacing = 10 };

            // Version + manual check row (clean inset row with pill button)
            var verRow = new Grid { ColumnSpacing = 10 };
            verRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            verRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var verInfoStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            var asmVer = typeof(SettingsWindow).Assembly.GetName().Version;
            string fallbackVersion = asmVer != null ? $"v{asmVer.Major}.{asmVer.Minor}.{asmVer.Build}" : "v1.1.84";
            var verValue = new TextBlock
            {
                Text = "当前版本 " + (updateService?.CurrentVersionDisplay ?? fallbackVersion),
                FontSize = 13, FontFamily = AppTypography.Ui, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = inkBrush, IsTextScaleFactorEnabled = false
            };
            var upToDateHint = new TextBlock
            {
                Text = "已是最新版本，后台将定期低频检查",
                FontSize = 11.5, Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap,
                IsTextScaleFactorEnabled = false
            };
            verInfoStack.Children.Add(verValue);
            verInfoStack.Children.Add(upToDateHint);
            verRow.Children.Add(verInfoStack);

            var checkNowButton = new Button
            {
                Content = "检查更新", Height = 30, MinWidth = 76, Padding = new Thickness(12, 0, 12, 0),
                CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0),
                Background = inputBackgroundBrush, Foreground = inkBrush,
                FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                VerticalAlignment = VerticalAlignment.Center
            };
            checkNowButton.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
            checkNowButton.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
            checkNowButton.Click += (_, __) =>
            {
                PopSpringElement(checkNowButton);
                if (updateService == null) return;
                _ = updateService.CheckForUpdatesManuallyAsync();
            };
            Grid.SetColumn(checkNowButton, 1);
            verRow.Children.Add(checkNowButton);
            body.Children.Add(verRow);

            // New version card (shown only when AvailableUpdate != null, directly below version row)
            var updateCardStack = new StackPanel { Spacing = 8 };
            var updateHeaderRow = new Grid();
            updateHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            updateHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var newVersionLabel = new TextBlock
            {
                FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = accentBlue, VerticalAlignment = VerticalAlignment.Center
            };
            var sizeLabel = new TextBlock
            {
                FontSize = 11.5, FontFamily = AppTypography.Numeric,
                Foreground = subInkBrush, VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(sizeLabel, 1);
            updateHeaderRow.Children.Add(newVersionLabel);
            updateHeaderRow.Children.Add(sizeLabel);
            updateCardStack.Children.Add(updateHeaderRow);

            var notesText = new TextBlock
            {
                FontSize = 12, Foreground = inkBrush, TextWrapping = TextWrapping.Wrap,
                LineHeight = 20, Padding = new Thickness(0, 2, 8, 2)
            };
            var notesScroller = new ScrollViewer
            {
                MaxHeight = 160,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = notesText
            };
            updateCardStack.Children.Add(notesScroller);

            var progressPanel = new StackPanel { Spacing = 4, Visibility = Visibility.Collapsed };
            var progressBar = new ProgressBar
            {
                Minimum = 0, Maximum = 100, Value = 0, Height = 4,
                Foreground = accentBlue
            };
            var progressRow = new Grid { ColumnSpacing = 8 };
            progressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            progressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var progressLabel = new TextBlock
            {
                FontSize = 11.5, Foreground = subInkBrush, TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
            };
            var cancelDownloadButton = new Button
            {
                Content = "取消", Height = 22, MinWidth = 0, Padding = new Thickness(8, 0, 8, 0),
                CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(0),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Foreground = subInkBrush, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            cancelDownloadButton.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
            cancelDownloadButton.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
            cancelDownloadButton.Click += (_, __) => updateService?.CancelUpdate();
            progressRow.Children.Add(progressLabel);
            Grid.SetColumn(cancelDownloadButton, 1);
            progressRow.Children.Add(cancelDownloadButton);
            progressPanel.Children.Add(progressBar);
            progressPanel.Children.Add(progressRow);
            updateCardStack.Children.Add(progressPanel);

            var updateButton = new Button
            {
                Content = "立即更新", Height = 34, HorizontalAlignment = HorizontalAlignment.Stretch,
                CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(0),
                Background = footerSaveBgBrush, Foreground = footerSaveFgBrush,
                FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.Medium
            };
            updateButton.Resources.SetResource("ButtonBackgroundPointerOver", footerSaveHoverBrush);
            updateButton.Resources.SetResource("ButtonBackgroundPressed", footerSavePressedBrush);
            updateButton.Resources.SetResource("ButtonForegroundPointerOver", footerSaveFgBrush);
            updateButton.Resources.SetResource("ButtonForegroundPressed", footerSaveFgBrush);
            updateButton.Click += (_, __) =>
            {
                if (updateService == null) return;
                PopSpringElement(updateButton);
                _ = updateService.StartUpdateAsync();
            };
            updateCardStack.Children.Add(updateButton);
            var ignoreUpdateButton = new Button
            {
                Content = "忽略此版本", Height = 30, MinWidth = 96,
                HorizontalAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 0, 12, 0),
                CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0),
                Background = inputBackgroundBrush, Foreground = subInkBrush,
                FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                Visibility = Visibility.Collapsed
            };
            ignoreUpdateButton.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
            ignoreUpdateButton.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
            ToolTipService.SetToolTip(ignoreUpdateButton, "隐藏这一版的提示，后台继续检查；下一版发布后再提醒。");
            ignoreUpdateButton.Click += (_, __) => updateService?.IgnoreAvailableUpdate();
            updateCardStack.Children.Add(ignoreUpdateButton);

            var updateCard = new Border
            {
                CornerRadius = new CornerRadius(12),
                Background = inputBackgroundBrush,
                Padding = new Thickness(12),
                Child = updateCardStack,
                Visibility = Visibility.Collapsed
            };
            body.Children.Add(updateCard);

            // Error & retry banner (directly below version/update section)
            var errorInk = updateErrorInkBrush;
            var errorStack = new StackPanel { Spacing = 6 };
            var errorText = new TextBlock { FontSize = 12, Foreground = errorInk, TextWrapping = TextWrapping.Wrap };
            errorStack.Children.Add(errorText);
            var errorActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var openLogButton = new Button
            {
                Content = "查看日志", Height = 26, MinWidth = 0, Padding = new Thickness(10, 0, 10, 0),
                CornerRadius = new CornerRadius(13), BorderThickness = new Thickness(0),
                Background = inputBackgroundBrush, Foreground = inkBrush, FontSize = 11.5,
                Visibility = Visibility.Collapsed
            };
            var retryButton = new Button
            {
                Content = "重试更新", Height = 26, MinWidth = 0, Padding = new Thickness(10, 0, 10, 0),
                CornerRadius = new CornerRadius(13), BorderThickness = new Thickness(0),
                Background = inputBackgroundBrush, Foreground = accentBlue, FontSize = 11.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Visibility = Visibility.Collapsed
            };
            string? currentLogPath = null;
            openLogButton.Click += (_, __) =>
            {
                if (string.IsNullOrWhiteSpace(currentLogPath)) return;
                try
                {
                    if (File.Exists(currentLogPath))
                        Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + currentLogPath + "\"") { UseShellExecute = true });
                    else
                    {
                        string? dir = Path.GetDirectoryName(currentLogPath);
                        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
                    }
                }
                catch { }
            };
            retryButton.Click += (_, __) =>
            {
                if (updateService == null) return;
                PopSpringElement(retryButton);
                _ = updateService.StartUpdateAsync();
            };
            errorActions.Children.Add(retryButton);
            errorActions.Children.Add(openLogButton);
            errorStack.Children.Add(errorActions);
            var errorBanner = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = updateErrorBgBrush,
                Padding = new Thickness(10, 8, 10, 8),
                Child = errorStack,
                Visibility = Visibility.Collapsed
            };
            body.Children.Add(errorBanner);

            // Dedicated User Guide row separated below the version & update block
            body.Children.Add(new Border { Height = 1, Background = dividerBrush, Opacity = 0.55, IsHitTestVisible = false });
            var guideRow = new Grid { ColumnSpacing = 10 };
            guideRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            guideRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var guideInfo = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            guideInfo.Children.Add(new TextBlock
            {
                Text = "使用说明", FontSize = 13, FontFamily = AppTypography.Ui,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = inkBrush,
                IsTextScaleFactorEnabled = false
            });
            guideInfo.Children.Add(new TextBlock
            {
                Text = "查看快捷操作与隐藏玩法", FontSize = 11.5, Foreground = subInkBrush,
                TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis,
                IsTextScaleFactorEnabled = false
            });
            guideRow.Children.Add(guideInfo);
            var guideButton = new Button
            {
                Content = "查看", Height = 30, MinWidth = 76, Padding = new Thickness(12, 0, 12, 0),
                CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0),
                Background = inputBackgroundBrush, Foreground = inkBrush,
                FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                VerticalAlignment = VerticalAlignment.Center
            };
            guideButton.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
            guideButton.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
            guideButton.Click += (_, __) => { PopSpringElement(guideButton); bridge.OpenWelcomeGuide(); };
            Grid.SetColumn(guideButton, 1);
            guideRow.Children.Add(guideButton);
            body.Children.Add(guideRow);

            // One-click local data backup & restore row (settings.xml + privacy.db)
            body.Children.Add(new Border { Height = 1, Background = dividerBrush, Opacity = 0.55, IsHitTestVisible = false });
            var backupSection = new StackPanel { Spacing = 6 };
            var backupRow = new Grid { ColumnSpacing = 10 };
            backupRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            backupRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var backupInfo = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            backupInfo.Children.Add(new TextBlock
            {
                Text = "数据备份", FontSize = 13, FontFamily = AppTypography.Ui,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = inkBrush,
                IsTextScaleFactorEnabled = false
            });
            backupInfo.Children.Add(new TextBlock
            {
                Text = "导出或恢复设置、金币与锦鲤", FontSize = 11.5, Foreground = subInkBrush,
                TextWrapping = TextWrapping.Wrap, IsTextScaleFactorEnabled = false
            });
            backupRow.Children.Add(backupInfo);
            var backupStatus = new TextBlock
            {
                FontSize = 11.5, LineHeight = 18, Foreground = subInkBrush,
                TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis,
                Visibility = Visibility.Collapsed, IsTextScaleFactorEnabled = false
            };
            var backupStatusTimer = DispatcherQueue.CreateTimer();
            backupStatusTimer.IsRepeating = false;
            void ClearBackupStatus()
            {
                backupStatusTimer.Stop();
                if (windowClosed) return;
                backupStatus.Visibility = Visibility.Collapsed;
                backupStatus.Text = "";
                ToolTipService.SetToolTip(backupStatus, null);
            }
            backupStatusTimer.Tick += (_, __) => ClearBackupStatus();
            void ShowBackupStatus(string text, bool isError, string? tooltip = null)
            {
                if (windowClosed) return;
                backupStatusTimer.Stop();
                backupStatus.Foreground = isError ? updateErrorInkBrush : accentBlue;
                backupStatus.TextWrapping = isError ? TextWrapping.Wrap : TextWrapping.NoWrap;
                backupStatus.TextTrimming = isError ? TextTrimming.None : TextTrimming.CharacterEllipsis;
                backupStatus.Text = text;
                ToolTipService.SetToolTip(backupStatus, tooltip);
                backupStatus.Visibility = Visibility.Visible;
                backupStatusTimer.Interval = TimeSpan.FromMilliseconds(isError ? 5000 : 3500);
                backupStatusTimer.Start();
            }
            HiddenForReuse += ClearBackupStatus;
            Closed += (_, __) => { backupStatusTimer.Stop(); HiddenForReuse -= ClearBackupStatus; };
            Button MakeBackupActionButton(string label)
            {
                var btn = new Button
                {
                    Content = label, Height = 30, MinWidth = 52, Padding = new Thickness(10, 0, 10, 0),
                    CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0),
                    Background = inputBackgroundBrush, Foreground = inkBrush,
                    FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                    VerticalAlignment = VerticalAlignment.Center
                };
                btn.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
                btn.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
                return btn;
            }
            var exportBackupBtn = MakeBackupActionButton("导出");
            var importBackupBtn = MakeBackupActionButton("恢复");
            var backupButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            backupButtons.Children.Add(exportBackupBtn);
            backupButtons.Children.Add(importBackupBtn);
            Grid.SetColumn(backupButtons, 1);
            backupRow.Children.Add(backupButtons);
            backupSection.Children.Add(backupRow);
            backupSection.Children.Add(backupStatus);
            exportBackupBtn.Click += async (_, __) =>
            {
                if (backupBusy || windowClosed) return;
                PopSpringElement(exportBackupBtn);
                backupBusy = true;
                exportBackupBtn.IsEnabled = false;
                importBackupBtn.IsEnabled = false;
                try
                {
                    var picker = new Windows.Storage.Pickers.FileSavePicker
                    {
                        SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Desktop,
                        SuggestedFileName = "YouPan-Backup-" + DateTime.Now.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture)
                    };
                    picker.FileTypeChoices.Add("有盼备份文件", new List<string> { ".zip" });
                    WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
                    var file = await picker.PickSaveFileAsync();
                    if (file == null || windowClosed) return;
                    await bridge.ExportBackupAsync(file.Path);
                    ShowBackupStatus("✓ 备份已导出（换机恢复后月薪需重填）", isError: false, tooltip: file.Name);
                }
                catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex))
                {
                    ShowBackupStatus("导出失败：" + ex.Message, isError: true);
                }
                finally
                {
                    backupBusy = false;
                    if (!windowClosed) { exportBackupBtn.IsEnabled = true; importBackupBtn.IsEnabled = true; }
                }
            };
            importBackupBtn.Click += async (_, __) =>
            {
                if (backupBusy || windowClosed) return;
                PopSpringElement(importBackupBtn);
                backupBusy = true;
                exportBackupBtn.IsEnabled = false;
                importBackupBtn.IsEnabled = false;
                try
                {
                    var picker = new Windows.Storage.Pickers.FileOpenPicker
                    {
                        SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Desktop
                    };
                    picker.FileTypeFilter.Add(".zip");
                    WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
                    var file = await picker.PickSingleFileAsync();
                    if (file == null || windowClosed) return;
                    var validation = await Task.Run(() => OffWorkWidget.DataBackupService.ValidateBackup(file.Path));
                    if (windowClosed) return;
                    if (!validation.Valid)
                    {
                        ShowBackupStatus(validation.ErrorMessage ?? "备份文件无效。", isError: true);
                        return;
                    }
                    var confirm = new ContentDialog
                    {
                        Title = "确认恢复数据备份",
                        Content = "将使用所选备份覆盖当前配置、金币与锦鲤进度，并自动重启有盼。\n\n恢复前系统会自动保存一份当前数据的安全备份；如跨电脑恢复，月薪需重新填写。",
                        PrimaryButtonText = "确认恢复",
                        CloseButtonText = "取消",
                        DefaultButton = ContentDialogButton.Close,
                        XamlRoot = root.XamlRoot,
                        RequestedTheme = root.ActualTheme
                    };
                    if (await confirm.ShowAsync() != ContentDialogResult.Primary || windowClosed) return;
                    var res = await bridge.RestoreBackupAndRestartAsync(file.Path);
                    if (!res.Valid)
                        ShowBackupStatus(res.ErrorMessage ?? "恢复失败。", isError: true);
                }
                catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex))
                {
                    ShowBackupStatus("恢复失败：" + ex.Message, isError: true);
                }
                finally
                {
                    backupBusy = false;
                    if (!windowClosed) { exportBackupBtn.IsEnabled = true; importBackupBtn.IsEnabled = true; }
                }
            };
            body.Children.Add(backupSection);

            // Contact Author card at the bottom of About (with compact diagnostic log export)
            body.Children.Add(new Border { Height = 1, Background = dividerBrush, Opacity = 0.55, IsHitTestVisible = false });
            var contactStack = new StackPanel { Spacing = 8 };
            var contactHeaderRow = new Grid { ColumnSpacing = 10 };
            contactHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            contactHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var contactHeader = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            contactHeader.Children.Add(new TextBlock
            {
                Text = "联系作者", FontSize = 13, FontFamily = AppTypography.Ui,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = inkBrush,
                IsTextScaleFactorEnabled = false
            });
            contactHeader.Children.Add(new TextBlock
            {
                Text = "反馈问题或建议欢迎来信", FontSize = 11.5, Foreground = subInkBrush,
                TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis,
                IsTextScaleFactorEnabled = false
            });
            contactHeaderRow.Children.Add(contactHeader);

            var exportDiagBtn = MakeBackupActionButton("导出日志");
            exportDiagBtn.MinWidth = 72;
            ToolTipService.SetToolTip(exportDiagBtn, "导出脱敏运行日志（不含薪资与隐私）");
            var diagStatus = new TextBlock
            {
                FontSize = 11.5, LineHeight = 18, Foreground = accentBlue,
                TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis,
                Visibility = Visibility.Collapsed, IsTextScaleFactorEnabled = false
            };
            var diagStatusTimer = DispatcherQueue.CreateTimer();
            diagStatusTimer.IsRepeating = false;
            void ClearDiagStatus()
            {
                diagStatusTimer.Stop();
                if (windowClosed) return;
                diagStatus.Visibility = Visibility.Collapsed;
                diagStatus.Text = "";
            }
            diagStatusTimer.Tick += (_, __) => ClearDiagStatus();
            void ShowDiagStatus(string text, bool isError)
            {
                if (windowClosed) return;
                diagStatusTimer.Stop();
                diagStatus.Foreground = isError ? updateErrorInkBrush : accentBlue;
                diagStatus.Text = text;
                diagStatus.Visibility = Visibility.Visible;
                diagStatusTimer.Interval = TimeSpan.FromMilliseconds(isError ? 5000 : 3500);
                diagStatusTimer.Start();
            }
            HiddenForReuse += ClearDiagStatus;
            Closed += (_, __) => { diagStatusTimer.Stop(); HiddenForReuse -= ClearDiagStatus; };
            bool diagBusy = false;
            exportDiagBtn.Click += async (_, __) =>
            {
                if (diagBusy || windowClosed) return;
                PopSpringElement(exportDiagBtn);
                diagBusy = true;
                exportDiagBtn.IsEnabled = false;
                try
                {
                    var picker = new Windows.Storage.Pickers.FileSavePicker
                    {
                        SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Desktop,
                        SuggestedFileName = "YouPan-Diagnostics-" + DateTime.Now.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture)
                    };
                    picker.FileTypeChoices.Add("有盼诊断日志", new List<string> { ".zip" });
                    WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
                    var file = await picker.PickSaveFileAsync();
                    if (file == null || windowClosed) return;
                    await bridge.ExportDiagnosticsAsync(file.Path);
                    ShowDiagStatus("✓ 已导出脱敏日志（不含隐私）", isError: false);
                }
                catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex))
                {
                    ShowDiagStatus("导出诊断失败：" + ex.Message, isError: true);
                }
                finally
                {
                    diagBusy = false;
                    if (!windowClosed) exportDiagBtn.IsEnabled = true;
                }
            };
            Grid.SetColumn(exportDiagBtn, 1);
            contactHeaderRow.Children.Add(exportDiagBtn);
            contactStack.Children.Add(contactHeaderRow);
            contactStack.Children.Add(diagStatus);

            const string authorEmail = "hi@youpan.dpdns.org";
            var emailRow = new Grid { ColumnSpacing = 8 };
            emailRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            emailRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            emailRow.Children.Add(new TextBlock
            {
                Text = authorEmail, FontSize = 12.5, FontFamily = AppTypography.Numeric,
                Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center,
                IsTextSelectionEnabled = true, TextTrimming = TextTrimming.CharacterEllipsis,
                IsTextScaleFactorEnabled = false
            });
            var copiedCheckBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 22, 163, 74));
            var copyFade = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(180) };
            var copySlide = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(200) };
            var copyLabelIdle = new TextBlock
            {
                Text = "复制邮箱", FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                Foreground = inkBrush, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false,
                Opacity = 1, Translation = System.Numerics.Vector3.Zero
            };
            var copyLabelDone = new TextBlock
            {
                FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                Foreground = inkBrush, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false,
                Opacity = 0, Translation = new System.Numerics.Vector3(0f, 4.5f, 0f)
            };
            copyLabelDone.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = "✓ ", Foreground = copiedCheckBrush });
            copyLabelDone.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = "已复制", Foreground = inkBrush });
            var copyLabelHost = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            copyLabelHost.Children.Add(copyLabelIdle);
            copyLabelHost.Children.Add(copyLabelDone);

            var copyBgTransition = new BrushTransition { Duration = TimeSpan.FromMilliseconds(220) };
            var copyPillBorder = new Border
            {
                Height = 28, MinWidth = 80, Padding = new Thickness(12, 0, 12, 0),
                CornerRadius = new CornerRadius(14),
                Background = inputBackgroundBrush,
                BackgroundTransition = animationSettings.AnimationsEnabled ? copyBgTransition : null,
                Child = copyLabelHost
            };
            var transparentBtnBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            var copyEmailButton = new Button
            {
                Content = copyPillBorder, Padding = new Thickness(0), MinWidth = 0, MinHeight = 0,
                CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(0),
                Background = transparentBtnBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            copyEmailButton.Resources.SetResource("ButtonBackgroundPointerOver", transparentBtnBrush);
            copyEmailButton.Resources.SetResource("ButtonBackgroundPressed", transparentBtnBrush);

            bool copyShowingDone = false;
            bool copyPointerOver = false;
            void SyncCopyPillBrush()
            {
                bool isDark = root.ActualTheme == ElementTheme.Dark;
                copiedCheckBrush.Color = isDark
                    ? Windows.UI.Color.FromArgb(255, 74, 222, 128)
                    : Windows.UI.Color.FromArgb(255, 22, 163, 74);
                copyPillBorder.BackgroundTransition = animationSettings.AnimationsEnabled ? copyBgTransition : null;
                copyPillBorder.Background = copyShowingDone
                    ? restPresetSelectionBrush
                    : (copyPointerOver ? timeHoverBrush : inputBackgroundBrush);
            }
            root.ActualThemeChanged += (_, __) => { if (!windowClosed) SyncCopyPillBrush(); };
            copyEmailButton.PointerEntered += (_, __) => { copyPointerOver = true; SyncCopyPillBrush(); };
            copyEmailButton.PointerExited += (_, __) => { copyPointerOver = false; SyncCopyPillBrush(); };

            void SetCopyVisualState(bool copied)
            {
                copyShowingDone = copied;
                bool anim = animationSettings.AnimationsEnabled;
                copyLabelIdle.OpacityTransition = anim ? copyFade : null;
                copyLabelDone.OpacityTransition = anim ? copyFade : null;
                copyLabelIdle.TranslationTransition = anim ? copySlide : null;
                copyLabelDone.TranslationTransition = anim ? copySlide : null;
                copyLabelIdle.Opacity = copied ? 0 : 1;
                copyLabelIdle.Translation = copied ? new System.Numerics.Vector3(0f, -4.5f, 0f) : System.Numerics.Vector3.Zero;
                copyLabelDone.Opacity = copied ? 1 : 0;
                copyLabelDone.Translation = copied ? System.Numerics.Vector3.Zero : new System.Numerics.Vector3(0f, 4.5f, 0f);
                SyncCopyPillBrush();
            }

            var copyResetTimer = DispatcherQueue.CreateTimer();
            copyResetTimer.Interval = TimeSpan.FromMilliseconds(1800);
            copyResetTimer.IsRepeating = false;
            copyResetTimer.Tick += (_, __) =>
            {
                if (!windowClosed) SetCopyVisualState(false);
            };
            Closed += (_, __) => copyResetTimer.Stop();
            copyEmailButton.Click += (_, __) =>
            {
                PopSoftPill(copyEmailButton);
                try
                {
                    var pkg = new Windows.ApplicationModel.DataTransfer.DataPackage();
                    pkg.SetText(authorEmail);
                    Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(pkg);
                    SetCopyVisualState(true);
                    copyResetTimer.Stop();
                    copyResetTimer.Start();
                }
                catch { }
            };
            Grid.SetColumn(copyEmailButton, 1);
            emailRow.Children.Add(copyEmailButton);
            contactStack.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = inputBackgroundBrush,
                Padding = new Thickness(12, 6, 6, 6),
                Child = emailRow
            });
            body.Children.Add(contactStack);
            body.Children.Add(new TextBlock
            {
                Text = "有盼为个人独立免费软件，仅通过 Microsoft Store 与官方页面免费提供；如为付费购得，请及时申请退款。",
                FontSize = 11,
                Foreground = subInkBrush,
                Opacity = 0.78,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 17,
                Margin = new Thickness(2, 2, 2, 0),
                IsTextScaleFactorEnabled = false
            });

            void ApplySnapshot(UpdateUiSnapshot snap)
            {
                // Unsubscribing cannot cancel a notification already queued by
                // the update worker. Never update controls after Closed.
                if (windowClosed) return;
                verValue.Text = "当前版本 " + snap.CurrentVersion;
                currentLogPath = snap.FailureLogPath;

                bool hasUpdate = snap.AvailableUpdate != null;
                if (StoreEnvironment.IsPackaged)
                {
                    bool storeChecking = snap.Phase == UpdatePhase.Checking;
                    bool storeError = !string.IsNullOrWhiteSpace(snap.ErrorMessage);
                    summaryText.Text = snap.CurrentVersion + (snap.StoreUpdateAvailable ? " · 商城有可用更新" : "");
                    summaryText.Foreground = snap.StoreUpdateAvailable ? accentBlue : subInkBrush;
                    checkNowButton.Content = storeChecking ? "检查中…" : "检查更新";
                    checkNowButton.IsEnabled = !storeChecking;
                    upToDateHint.Text = storeChecking ? "正在检查 Microsoft Store 更新…" :
                        string.IsNullOrWhiteSpace(snap.StatusMessage) ? "由 Microsoft Store 托管更新，后台将定期检查" : snap.StatusMessage;
                    upToDateHint.Visibility = Visibility.Visible;
                    updateCard.Visibility = snap.StoreUpdateAvailable ? Visibility.Visible : Visibility.Collapsed;
                    newVersionLabel.Text = string.IsNullOrEmpty(snap.StoreUpdateVersion)
                        ? "Microsoft Store 有可用更新" : "发现新版本 v" + snap.StoreUpdateVersion;
                    ignoreUpdateButton.Visibility = !string.IsNullOrEmpty(snap.StoreUpdateVersion)
                        ? Visibility.Visible : Visibility.Collapsed;
                    ignoreUpdateButton.IsEnabled = snap.CanIgnoreUpdate;
                    sizeLabel.Text = "";
                    notesText.Text = "前往 Microsoft Store 查看版本说明并更新。";
                    updateButton.Content = "前往商城更新";
                    updateButton.IsEnabled = !storeChecking;
                    progressPanel.Visibility = cancelDownloadButton.Visibility = Visibility.Collapsed;
                    errorBanner.Visibility = storeError ? Visibility.Visible : Visibility.Collapsed;
                    errorText.Text = snap.ErrorMessage ?? "";
                    retryButton.Visibility = openLogButton.Visibility = Visibility.Collapsed;
                    if (headerUpdateButton != null)
                    {
                        headerUpdateButton.Visibility = snap.StoreUpdateAvailable ? Visibility.Visible : Visibility.Collapsed;
                        headerUpdateButton.IsEnabled = !storeChecking;
                        if (headerUpdateDot != null)
                            headerUpdateDot.Visibility = snap.StoreUpdateAvailable ? Visibility.Visible : Visibility.Collapsed;
                        string tip = "商城有可用更新，点击前往 Microsoft Store";
                        ToolTipService.SetToolTip(headerUpdateButton, tip);
                        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(headerUpdateButton, tip);
                    }
                    return;
                }
                bool checking = snap.Phase == UpdatePhase.Checking;
                bool busy = snap.Phase is UpdatePhase.Downloading or UpdatePhase.Verifying or UpdatePhase.PreparingInstall;
                ignoreUpdateButton.Visibility = hasUpdate ? Visibility.Visible : Visibility.Collapsed;
                ignoreUpdateButton.IsEnabled = snap.CanIgnoreUpdate;
                bool hasError = !string.IsNullOrWhiteSpace(snap.ErrorMessage);

                if (checking)
                {
                    summaryText.Text = $"{snap.CurrentVersion} · 正在检查更新…";
                    summaryText.Foreground = accentBlue;
                }
                else if (busy && hasUpdate)
                {
                    summaryText.Text = $"正在更新至 v{snap.AvailableUpdate!.Version}…";
                    summaryText.Foreground = accentBlue;
                }
                else if (hasUpdate)
                {
                    summaryText.Text = $"{snap.CurrentVersion} · 发现新版本 v{snap.AvailableUpdate!.Version}";
                    summaryText.Foreground = accentBlue;
                }
                else if (hasError)
                {
                    summaryText.Text = $"{snap.CurrentVersion} · 检查/更新失败";
                    summaryText.Foreground = errorInk;
                }
                else
                {
                    summaryText.Text = snap.CurrentVersion;
                    summaryText.Foreground = subInkBrush;
                }

                checkNowButton.IsEnabled = !checking && !busy;
                checkNowButton.Content = checking ? "检查中…" : "检查更新";
                checkNowButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;

                if (checking)
                {
                    upToDateHint.Text = "正在检查最新版本…";
                    upToDateHint.Visibility = Visibility.Visible;
                }
                else if (!hasUpdate && !hasError)
                {
                    upToDateHint.Text = string.IsNullOrWhiteSpace(snap.StatusMessage)
                        ? "已是最新版本，后台将定期低频检查"
                        : snap.StatusMessage;
                    upToDateHint.Visibility = Visibility.Visible;
                }
                else
                {
                    upToDateHint.Visibility = Visibility.Collapsed;
                }
                updateCard.Visibility = hasUpdate ? Visibility.Visible : Visibility.Collapsed;

                if (hasUpdate)
                {
                    var u = snap.AvailableUpdate!;
                    newVersionLabel.Text = $"发现新版本 v{u.Version}";
                    sizeLabel.Text = u.InstallerSize > 0 ? $"{u.InstallerSize / 1048576.0:0.0} MB" : "";
                    notesText.Text = FormatReleaseNotes(u.ReleaseNotes);
                    cancelDownloadButton.Visibility = snap.Phase == UpdatePhase.Downloading ? Visibility.Visible : Visibility.Collapsed;
                    progressPanel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
                    progressBar.IsIndeterminate = snap.Phase is UpdatePhase.Verifying or UpdatePhase.PreparingInstall || (snap.Phase == UpdatePhase.Downloading && snap.DownloadProgress <= 0);
                    progressBar.Value = Math.Clamp(snap.DownloadProgress * 100.0, 0, 100);
                    progressLabel.Text = snap.StatusMessage;

                    updateButton.IsEnabled = snap.CanStartUpdate;
                    updateButton.Content = snap.Phase switch
                    {
                        UpdatePhase.Downloading => "正在下载…",
                        UpdatePhase.Verifying => "正在校验…",
                        UpdatePhase.PreparingInstall => "正在静默更新…",
                        UpdatePhase.Error => "重试更新",
                        _ => "立即更新"
                    };
                }

                errorBanner.Visibility = hasError ? Visibility.Visible : Visibility.Collapsed;
                if (hasError)
                {
                    errorText.Text = snap.ErrorMessage;
                    openLogButton.Visibility = !string.IsNullOrWhiteSpace(snap.FailureLogPath) ? Visibility.Visible : Visibility.Collapsed;
                    retryButton.Visibility = hasUpdate && snap.CanStartUpdate ? Visibility.Visible : Visibility.Collapsed;
                }

                if (headerUpdateButton != null)
                {
                    headerUpdateButton.Visibility = hasUpdate ? Visibility.Visible : Visibility.Collapsed;
                    headerUpdateButton.IsEnabled = snap.CanStartUpdate;
                    if (headerUpdateDot != null)
                        headerUpdateDot.Visibility = hasUpdate && !busy ? Visibility.Visible : Visibility.Collapsed;
                    if (headerUpdateSpin != null)
                    {
                        bool shouldSpin = hasUpdate && busy && animationSettings.AnimationsEnabled;
                        if (shouldSpin && !headerUpdateSpinning)
                        {
                            headerUpdateSpinning = true;
                            headerUpdateSpin.Begin();
                        }
                        else if (!shouldSpin && headerUpdateSpinning)
                        {
                            headerUpdateSpinning = false;
                            headerUpdateSpin.Stop();
                            if (headerUpdateRotate != null) headerUpdateRotate.Angle = 0;
                        }
                    }
                    if (hasUpdate)
                    {
                        string tip = busy
                            ? (string.IsNullOrWhiteSpace(snap.StatusMessage) ? $"正在更新至 v{snap.AvailableUpdate!.Version}…" : snap.StatusMessage)
                            : $"发现新版本 v{snap.AvailableUpdate!.Version}，点击立即更新";
                        ToolTipService.SetToolTip(headerUpdateButton, tip);
                        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(headerUpdateButton, tip);
                    }
                }
            }

            if (updateService != null)
            {
                ApplySnapshot(updateService.GetSnapshot());
                void OnStateChanged(UpdateUiSnapshot snap)
                {
                    if (windowClosed) return;
                    try { DispatcherQueue.TryEnqueue(() => ApplySnapshot(snap)); } catch { }
                }
                updateService.StateChanged += OnStateChanged;
                Closed += (_, __) => updateService.StateChanged -= OnStateChanged;
            }
            else
            {
                summaryText.Text = "当前版本";
            }

            return CreateOptionsSection("关于", body, null, summaryText, null, openAction => expandAboutSection = openAction, scrollToBottomOnOpen: true);
        }

        FrameworkElement BuildRestContent()
        {
            var panel = new StackPanel { Spacing = 10 };

            var presets = new Grid { ColumnSpacing = 2 };
            restPresetButtons.Clear();
            string[] presetNames = { "双休", "单休", "大小周", "自定义" };
            for (int i = 0; i < presetNames.Length; i++)
            {
                int choice = i;
                presets.ColumnDefinitions.Add(new ColumnDefinition());
                var preset = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton
                {
                    Content = presetNames[i], MinHeight = 32, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0),
                    Padding = new Thickness(4, 4, 4, 4), MinWidth = 0, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Stretch,
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Foreground = inkBrush
                };
                foreach (string state in new[] { "", "PointerOver", "Pressed" })
                {
                    preset.Resources.SetResource("ToggleButtonBackground" + state, new SolidColorBrush(Microsoft.UI.Colors.Transparent));
                    preset.Resources.SetResource("ToggleButtonBackgroundChecked" + state, new SolidColorBrush(Microsoft.UI.Colors.Transparent));
                    preset.Resources.SetResource("ToggleButtonForegroundChecked" + state, inkBrush);
                    preset.Resources.SetResource("ToggleButtonBorderBrushChecked" + state, new SolidColorBrush(Microsoft.UI.Colors.Transparent));
                }
                preset.Click += (_, __) => SelectPreset(choice);
                restPresetButtons.Add(preset); Grid.SetColumn(preset, i); presets.Children.Add(preset);
            }
            void SelectPreset(int choice)
            {
                if (choice == 3) { SwitchScheduleMode("custom"); dayTimeExpanded = true; alternatingWeekends = false; customRestPreset = true; UpdateRestPresets(); }
                else if (choice == 2) SetWeek(AlternatingWeekMask(), true);
                else SetWeek(choice == 0 ? doubleRestDays : singleRestDays);
            }

            var presetInput = new Grid
            {
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                ManipulationMode = ManipulationModes.None
            };
            uint? presetPointer = null;
            Windows.Foundation.Point presetPress = default;
            double presetScrollStart = 0;
            int presetAxis = 0, pressedChoice = -1, lastSlideChoice = -1;
            int ChoiceAt(double x) => presets.ActualWidth > 0
                ? Math.Clamp((int)(x / presets.ActualWidth * restPresetButtons.Count), 0, restPresetButtons.Count - 1) : -1;
            void SlideTo(double x)
            {
                int choice = ChoiceAt(x);
                if (choice >= 0 && choice != lastSlideChoice) { lastSlideChoice = choice; SelectPreset(choice); }
            }
            presetInput.PointerPressed += (_, e) =>
            {
                var point = e.GetCurrentPoint(presetInput);
                if (presetPointer.HasValue || (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse && !point.Properties.IsLeftButtonPressed)) return;
                if (!presetInput.CapturePointer(e.Pointer)) return;
                presetPointer = e.Pointer.PointerId;
                presetPress = e.GetCurrentPoint(windowSurface).Position;
                presetScrollStart = settingsScroll.VerticalOffset;
                presetAxis = 0;
                lastSlideChoice = -1;
                pressedChoice = ChoiceAt(point.Position.X);
                if (pressedChoice >= 0) restPresetButtons[pressedChoice].Focus(FocusState.Pointer);
                e.Handled = true;
            };
            presetInput.PointerMoved += (_, e) =>
            {
                if (presetPointer != e.Pointer.PointerId) return;
                var point = e.GetCurrentPoint(presetInput).Position;
                var gesturePoint = e.GetCurrentPoint(windowSurface).Position;
                double dx = gesturePoint.X - presetPress.X, dy = gesturePoint.Y - presetPress.Y;
                if (presetAxis == 0 && Math.Max(Math.Abs(dx), Math.Abs(dy)) > 6)
                    presetAxis = Math.Abs(dx) > Math.Abs(dy) ? 1 : 2;
                if (presetAxis == 1) SlideTo(point.X);
                else if (presetAxis == 2 && e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse)
                    settingsScroll.ChangeView(null, Math.Clamp(presetScrollStart - dy, 0, settingsScroll.ScrollableHeight), null, true);
                e.Handled = true;
            };
            presetInput.PointerReleased += (_, e) =>
            {
                if (presetPointer != e.Pointer.PointerId) return;
                var point = e.GetCurrentPoint(presetInput).Position;
                if (presetAxis == 1) SlideTo(point.X);
                else if (presetAxis == 0 && point.X >= 0 && point.X <= presetInput.ActualWidth && point.Y >= 0 && point.Y <= presetInput.ActualHeight && ChoiceAt(point.X) == pressedChoice)
                    SelectPreset(pressedChoice);
                presetPointer = null;
                presetInput.ReleasePointerCapture(e.Pointer);
                e.Handled = true;
            };
            presetInput.PointerCanceled += (_, e) =>
            {
                if (presetPointer != e.Pointer.PointerId) return;
                presetPointer = null;
                presetInput.ReleasePointerCapture(e.Pointer);
                UpdateRestPresets();
            };
            presetInput.PointerCaptureLost += (_, e) =>
            {
                if (presetPointer == e.Pointer.PointerId) { presetPointer = null; UpdateRestPresets(); }
            };
            restPresetIndicator = new Border
            {
                Background = restPresetSelectionBrush, BorderBrush = restPresetBorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false
            };
            Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetIsTranslationEnabled(restPresetIndicator, true);
            restPresetTrack = presets;
            var indicatorLayer = new Grid { IsHitTestVisible = false };
            indicatorLayer.Children.Add(restPresetIndicator);
            indicatorLayer.SizeChanged += (_, e) =>
            {
                int selected = restPresetButtons.FindIndex(button => button.IsChecked == true);
                if (selected >= 0) UpdateRestPresetIndicator(selected, false);
            };
            var presetHost = new Grid();
            presetHost.Children.Add(indicatorLayer);
            presetHost.Children.Add(presets);
            presetHost.Children.Add(presetInput);
            panel.Children.Add(new Border { Background = inputBackgroundBrush, CornerRadius = new CornerRadius(10), Padding = new Thickness(3), Child = presetHost });

            alternatingWeekRow = new Grid { ColumnSpacing = 8 };
            alternatingWeekRow.ColumnDefinitions.Add(new ColumnDefinition());
            alternatingWeekRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            alternatingWeekRow.Children.Add(new TextBlock { Text = "本周安排", FontSize = 13, Foreground = subInkBrush, VerticalAlignment = VerticalAlignment.Center });
            var weekPhaseGrid = new Grid { ColumnSpacing = 2 };
            weekPhaseGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            weekPhaseGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var transparentPhase = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            Button MakeWeekPhaseBtn(string label)
            {
                var btn = new Button
                {
                    Content = label, Height = 28, MinWidth = 0, Padding = new Thickness(12, 0, 12, 0),
                    CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(0),
                    FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center
                };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(btn, "大小周本周安排：" + label);
                ApplySegmentHover(btn);
                return btn;
            }
            var doubleWeekBtn = MakeWeekPhaseBtn("本周双休");
            var singleWeekBtn = MakeWeekPhaseBtn("本周单休");
            Grid.SetColumn(singleWeekBtn, 1);
            weekPhaseGrid.Children.Add(doubleWeekBtn);
            weekPhaseGrid.Children.Add(singleWeekBtn);
            void SyncWeekPhaseVisual(bool isDouble)
            {
                doubleWeekBtn.Background = isDouble ? restPresetSelectionBrush : transparentPhase;
                doubleWeekBtn.BorderBrush = isDouble ? restPresetBorderBrush : transparentPhase;
                doubleWeekBtn.BorderThickness = new Thickness(isDouble ? 1 : 0);
                doubleWeekBtn.Foreground = isDouble ? inkBrush : subInkBrush;
                doubleWeekBtn.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
                singleWeekBtn.Background = isDouble ? transparentPhase : restPresetSelectionBrush;
                singleWeekBtn.BorderBrush = isDouble ? transparentPhase : restPresetBorderBrush;
                singleWeekBtn.BorderThickness = new Thickness(isDouble ? 0 : 1);
                singleWeekBtn.Foreground = isDouble ? subInkBrush : inkBrush;
                singleWeekBtn.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
            }
            void SelectWeekPhase(bool isDouble, Button clicked)
            {
                PopSpringElement(clicked);
                doubleRestWeekStart = OffWorkWidget.Logic.WeekStart(DateTime.Today).AddDays(isDouble ? 0 : 7);
                MarkFormDirty();
                SyncWeekPhaseVisual(isDouble);
                if (alternatingWeekends) SetWeek(AlternatingWeekMask(), true);
            }
            doubleWeekBtn.Click += (_, __) => SelectWeekPhase(true, doubleWeekBtn);
            singleWeekBtn.Click += (_, __) => SelectWeekPhase(false, singleWeekBtn);
            SyncWeekPhaseVisual(AlternatingWeekMask() == 65);
            var weekPhaseSwitch = new Border
            {
                Background = inputBackgroundBrush, CornerRadius = new CornerRadius(9),
                Padding = new Thickness(2), Child = weekPhaseGrid
            };
            Grid.SetColumn(weekPhaseSwitch, 1); alternatingWeekRow.Children.Add(weekPhaseSwitch);
            alternatingWeekReveal = new Border { Child = alternatingWeekRow, Visibility = Visibility.Collapsed, Height = 0, Opacity = 0 };
            var dayGroup = new StackPanel();
            dayGroup.Children.Add(alternatingWeekReveal);
            panel.Children.Add(dayGroup);

            var daysGrid = new Grid { ColumnSpacing = 6, Margin = new Thickness(0, 4, 0, 2) };
            for (int i = 0; i < 7; i++) daysGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            string[] names = { "日", "一", "二", "三", "四", "五", "六" };
            weekdays.Clear();
            var weekdayButtons = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton[7];
            for (int column = 0; column < 7; column++)
            {
                int i = (column + 1) % 7;
                string day = "周" + names[i];
                var cb = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton
                {
                    Content = names[i],
                    IsChecked = ((alternatingWeekends ? AlternatingWeekMask() : current.RestDays) & (1 << i)) != 0,
                    FontFamily = AppTypography.Ui, FontSize = 13,
                    Height = 32, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
                    CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center
                };
                foreach (string state in new[] { "", "PointerOver", "Pressed" })
                {
                    cb.Resources.SetResource("ToggleButtonBackgroundChecked" + state,
                        state == "PointerOver" ? timeHoverBrush : state == "Pressed" ? timePressedBrush : restPresetSelectionBrush);
                    cb.Resources.SetResource("ToggleButtonForegroundChecked" + state, inkBrush);
                    cb.Resources.SetResource("ToggleButtonBorderBrushChecked" + state, restPresetBorderBrush);
                }
                cb.Resources.SetResource("ToggleButtonBackgroundPointerOver", timeHoverBrush);
                cb.Resources.SetResource("ToggleButtonBackgroundPressed", timePressedBrush);
                void UpdateDay()
                {
                    bool selected = cb.IsChecked == true;
                    cb.Background = selected ? restPresetSelectionBrush : inputBackgroundBrush;
                    cb.Foreground = inkBrush;
                    cb.BorderBrush = selected ? restPresetBorderBrush : dividerBrush;
                    cb.BorderThickness = new Thickness(selected ? 1 : 0);
                    cb.Padding = new Thickness(0, selected ? 2 : 0, 0, 0);
                    string description = day + (selected ? "：休息日" : "：工作日");
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(cb, description);
                }
                void ChangeDay()
                {
                    UpdateDay();
                    if (!settingRestPreset)
                    {
                        int mask = weekdays.Select((d, index) => d.IsChecked == true ? 1 << index : 0).Sum();
                        int count = OffWorkWidget.Logic.RestDayCount(mask);
                        if (count == 1) singleRestDays = mask;
                        if (count == 2) doubleRestDays = mask;
                        SwitchScheduleMode(customRestPreset ? "custom" : count == 2 ? "double" : count == 1 ? "single" : "custom");
                        alternatingWeekends = false; UpdateRestPresets();
                        MarkFormDirty();
                    }
                }
                cb.Checked += (_, __) => ChangeDay();
                cb.Unchecked += (_, __) => ChangeDay();
                UpdateDay();
                weekdayButtons[i] = cb;
                Grid.SetColumn(cb, column);
                daysGrid.Children.Add(cb);
            }
            weekdays.AddRange(weekdayButtons);
            dayGroup.Children.Add(daysGrid);
            restWeekHint = new TextBlock { FontSize = 12, LineHeight = 19, Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap };
            panel.Children.Add(restWeekHint);
            UpdateRestPresets();
            restPlanContent = panel;
            panel = new StackPanel { Spacing = 10 };



            var holidayRow = new Grid();
            holidayRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            holidayRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var holidayTitle = new TextBlock { Text = "中国节假日与调休", FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.Medium, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center };
            holidays = CreateGreenSwitch(current.UseChinaHolidays);
            holidays.Toggled += (_, __) => MarkFormDirty();
            Grid.SetColumn(holidayTitle, 0); holidayRow.Children.Add(holidayTitle);
            Grid.SetColumn(holidays, 1); holidayRow.Children.Add(holidays);


            var holidayStatusRow = new Grid();
            holidayStatusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            holidayStatusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            int TargetHolidayYear() => current.Calendar?.EffectiveYear(DateTime.Today) ?? DateTime.Today.Year;
            holidayStatus = new TextBlock { Text = current.Calendar == null ? "节假日数据未加载" : current.Calendar.Status(TargetHolidayYear()), FontSize = 12, Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            var updateBtn = new Button { Content = "更新", Height = 32, MinWidth = 64, Padding = new Thickness(12, 4, 12, 4), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0), Background = inputBackgroundBrush, Foreground = inkBrush, FontSize = 13 };
            updateBtn.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
            updateBtn.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
            updateBtn.Click += async (_, __) =>
            {
                if (current.Calendar == null) return;
                updateBtn.IsEnabled = false; holidayStatus.Text = "正在更新节假日…";
                try
                {
                    // Once the current year's holidays have all passed, jump straight to next year.
                    int targetYear = TargetHolidayYear();
                    await Task.WhenAll(
                        current.Calendar.RefreshAsync(targetYear, true),
                        current.Calendar.RefreshAsync(targetYear + 1, true));
                    if (!windowClosed) holidayStatus.Text = current.Calendar.Status(TargetHolidayYear());
                }
                catch { if (!windowClosed) holidayStatus.Text = "更新失败，继续使用本地安排。"; }
                finally { if (!windowClosed) updateBtn.IsEnabled = true; }
            };
            void OnHolidayWindowActivated(object sender, WindowActivatedEventArgs args)
            {
                if (windowClosed || current.Calendar == null || !updateBtn.IsEnabled) return;
                holidayStatus.Text = current.Calendar.Status(TargetHolidayYear());
            }
            Activated += OnHolidayWindowActivated;
            Closed += (_, __) => Activated -= OnHolidayWindowActivated;
            Grid.SetColumn(holidayStatus, 0); holidayStatusRow.Children.Add(holidayStatus);
            Grid.SetColumn(updateBtn, 1); holidayStatusRow.Children.Add(updateBtn);



            var adjustmentBody = new StackPanel { Spacing = 10 };
            adjustmentBody.Children.Add(holidayRow);
            adjustmentBody.Children.Add(holidayStatusRow);
            adjustmentBody.Children.Add(new Border { Height = 1, Background = dividerBrush, Margin = new Thickness(0, 4, 0, 4) });
            adjustmentBody.Children.Add(new TextBlock { Text = "手动调休", FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.Medium, Foreground = inkBrush });
            var adjustmentReveal = new Border { Child = adjustmentBody, Padding = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
            var adjustmentClip = new RectangleGeometry();
            var adjustmentClock = new Stopwatch();
            var adjustmentRotation = new RotateTransform();
            bool adjustmentOpen = false, adjustmentAnimating = false;
            double adjustmentHeight = 0, adjustmentFrom = 0, adjustmentTo = 0, adjustmentOpacityFrom = 0, adjustmentAngleFrom = 0;
            var adjustmentHeader = new Button
            {
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
                Padding = new Thickness(0), MinHeight = 36, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            adjustmentHeader.Resources.SetResource("ButtonBackgroundPointerOver", new SolidColorBrush(Microsoft.UI.Colors.Transparent));
            adjustmentHeader.Resources.SetResource("ButtonBackgroundPressed", new SolidColorBrush(Microsoft.UI.Colors.Transparent));
            var adjustmentTitle = new Grid { ColumnSpacing = 8 };
            adjustmentTitle.ColumnDefinitions.Add(new ColumnDefinition());
            adjustmentTitle.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            adjustmentTitle.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            adjustmentTitle.Children.Add(new TextBlock { Text = "调休", FontSize = 14, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center });
            adjustmentSummary = new TextBlock { FontSize = 12, Foreground = subInkBrush, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(adjustmentSummary, 1); adjustmentTitle.Children.Add(adjustmentSummary);
            var adjustmentChevron = CreateChevron();
            var adjustmentArrowSurface = CreateChevronSurface(adjustmentHeader, adjustmentChevron);
            Grid.SetColumn(adjustmentArrowSurface, 2); adjustmentTitle.Children.Add(adjustmentArrowSurface);
            adjustmentChevron.RenderTransform = adjustmentRotation;
            void FinishAdjustmentReveal()
            {
                CompositionTarget.Rendering -= AnimateAdjustmentReveal;
                adjustmentAnimating = false; adjustmentClock.Stop();
                adjustmentHeight = adjustmentTo;
                adjustmentReveal.Visibility = adjustmentOpen ? Visibility.Visible : Visibility.Collapsed;
                adjustmentReveal.Height = double.NaN; adjustmentReveal.Clip = null;
                adjustmentBody.Height = double.NaN;
                adjustmentReveal.Opacity = adjustmentOpen ? 1 : 0;
                adjustmentRotation.Angle = adjustmentOpen ? 90 : 0;
            }
            void AnimateAdjustmentReveal(object? sender, object args)
            {
                if (windowClosed) { FinishAdjustmentReveal(); return; }
                double progress = animationSettings.AnimationsEnabled ? Math.Clamp(adjustmentClock.Elapsed.TotalMilliseconds / 260, 0, 1) : 1;
                double eased = progress * progress * (3 - 2 * progress);
                adjustmentHeight = adjustmentFrom + (adjustmentTo - adjustmentFrom) * eased;
                adjustmentReveal.Height = adjustmentHeight;
                adjustmentReveal.Opacity = adjustmentOpacityFrom + ((adjustmentOpen ? 1 : 0) - adjustmentOpacityFrom) * eased;
                adjustmentClip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, panel.ActualWidth), Math.Max(0, adjustmentHeight));
                adjustmentReveal.Clip = adjustmentClip;
                adjustmentRotation.Angle = adjustmentAngleFrom + ((adjustmentOpen ? 90 : 0) - adjustmentAngleFrom) * eased;
                if (progress >= 1) FinishAdjustmentReveal();
            }
            void UpdateAdjustmentReveal()
            {
                adjustmentFrom = adjustmentAnimating ? adjustmentHeight : adjustmentReveal.Visibility == Visibility.Collapsed ? 0 : adjustmentReveal.ActualHeight;
                adjustmentBody.Height = double.NaN;
                adjustmentBody.Measure(new Windows.Foundation.Size(Math.Max(1, panel.ActualWidth), double.PositiveInfinity));
                double naturalHeight = adjustmentBody.DesiredSize.Height + adjustmentReveal.Padding.Top + adjustmentReveal.Padding.Bottom;
                adjustmentTo = adjustmentOpen ? naturalHeight : 0;
                adjustmentOpacityFrom = adjustmentReveal.Visibility == Visibility.Collapsed ? 0 : adjustmentReveal.Opacity;
                adjustmentAngleFrom = adjustmentRotation.Angle;
                adjustmentReveal.IsHitTestVisible = adjustmentOpen;
                if (!root.IsLoaded || !animationSettings.AnimationsEnabled)
                { FinishAdjustmentReveal(); return; }
                adjustmentBody.Height = Math.Max(0, naturalHeight - adjustmentReveal.Padding.Top - adjustmentReveal.Padding.Bottom);
                adjustmentReveal.Visibility = Visibility.Visible;
                adjustmentClock.Restart();
                if (!adjustmentAnimating) { adjustmentAnimating = true; CompositionTarget.Rendering += AnimateAdjustmentReveal; }
                AnimateAdjustmentReveal(null, null!);
            }
            Closed += (_, __) => { CompositionTarget.Rendering -= AnimateAdjustmentReveal; adjustmentClock.Stop(); };
            refreshAdjustmentReveal = () => { if (adjustmentOpen) UpdateAdjustmentReveal(); };
            adjustmentHeader.Content = adjustmentTitle;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(adjustmentHeader, "调休，展开编辑");
            adjustmentHeader.Click += (_, __) =>
            {
                bool open = adjustmentOpen = !adjustmentOpen;
                UpdateAdjustmentReveal();

                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(adjustmentHeader, open ? "调休，收起编辑" : "调休，展开编辑");
            };
            var adjustmentGroup = new StackPanel();
            adjustmentGroup.Children.Add(adjustmentHeader);
            adjustmentBody.Children.Add(new TextBlock { Text = "手动安排优先于每周规则和节假日", FontSize = 12, Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap });

            var adjustGrid = new Grid { ColumnSpacing = 8, RowSpacing = 6 };
            adjustGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            adjustGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            adjustGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            adjustGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var from = new CalendarDatePicker { Date = DateTimeOffset.Now.Date, PlaceholderText = "开始日期", Height = 38, FontSize = 13.5, FontFamily = AppTypography.Ui, Background = inputBackgroundBrush, Foreground = inkBrush, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(9), HorizontalAlignment = HorizontalAlignment.Stretch };
            var to = new CalendarDatePicker { Date = DateTimeOffset.Now.Date, PlaceholderText = "结束日期", Height = 38, FontSize = 13.5, FontFamily = AppTypography.Ui, Background = inputBackgroundBrush, Foreground = inkBrush, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(9), HorizontalAlignment = HorizontalAlignment.Stretch };
            var compactCalendar = new Style { TargetType = typeof(CalendarView) };
            if (Application.Current.Resources.TryGetValue("DefaultCalendarViewStyle", out var defaultCalStyle) && defaultCalStyle is Style calBaseStyle) compactCalendar.BasedOn = calBaseStyle;
            compactCalendar.Setters.Add(new Setter(FrameworkElement.WidthProperty, 240d));
            compactCalendar.Setters.Add(new Setter(FrameworkElement.HeightProperty, 292d));
            compactCalendar.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 0d));
            compactCalendar.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 0d));
            compactCalendar.Setters.Add(new Setter(CalendarView.DayItemFontSizeProperty, 13d));
            compactCalendar.Setters.Add(new Setter(CalendarView.MonthYearItemFontSizeProperty, 13d));
            compactCalendar.Setters.Add(new Setter(CalendarView.DayItemMarginProperty, new Thickness(0)));
            var compactDay = new Style { TargetType = typeof(CalendarViewDayItem) };
            if (Application.Current.Resources.TryGetValue(typeof(CalendarViewDayItem), out var defaultDayStyle) && defaultDayStyle is Style dayBaseStyle) compactDay.BasedOn = dayBaseStyle;
            compactDay.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 32d));
            compactDay.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 32d));
            compactDay.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0)));
            compactDay.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
            compactCalendar.Setters.Add(new Setter(CalendarView.CalendarViewDayItemStyleProperty, compactDay));
            foreach (var picker in new[] { from, to })
            {
                picker.MinWidth = 0;
                picker.CalendarViewStyle = compactCalendar;





                picker.Resources.SetResource("CalendarDatePickerBackgroundPointerOver", timeHoverBrush);
                picker.Resources.SetResource("CalendarDatePickerBackgroundPressed", timePressedBrush);
            }
            var fromColumn = new StackPanel { Spacing = 4 };
            fromColumn.Children.Add(new TextBlock { Text = "开始日期", FontSize = 12, Foreground = subInkBrush }); fromColumn.Children.Add(from);
            var toColumn = new StackPanel { Spacing = 4 };
            toColumn.Children.Add(new TextBlock { Text = "结束日期", FontSize = 12, Foreground = subInkBrush }); toColumn.Children.Add(to);
            Grid.SetColumn(fromColumn, 0); adjustGrid.Children.Add(fromColumn);
            Grid.SetColumn(toColumn, 1); adjustGrid.Children.Add(toColumn);

            bool adjustIsWorkday = false;
            var typeTrack = new Border
            {
                Height = 36,
                Background = inputBackgroundBrush,
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(3),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center
            };
            var typeHost = new Grid();
            var typeThumb = new Border
            {
                Background = restPresetSelectionBrush,
                BorderBrush = restPresetBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Stretch,
                IsHitTestVisible = false
            };
            var typeThumbSlide = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(220) };
            var typeCols = new Grid { ColumnSpacing = 3 };
            typeCols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            typeCols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Button MakeTypeTab(string text, int col)
            {
                var btn = new Button
                {
                    Content = new TextBlock
                    {
                        Text = text, FontFamily = AppTypography.Ui, FontSize = 13,
                        FontWeight = Microsoft.UI.Text.FontWeights.Normal,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        IsTextScaleFactorEnabled = false
                    },
                    MinHeight = 0, MinWidth = 0,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    BorderThickness = new Thickness(0),
                    CornerRadius = new CornerRadius(7),
                    UseSystemFocusVisuals = false
                };
                btn.Resources.SetResource("ButtonBackgroundPointerOver", new SolidColorBrush(Microsoft.UI.Colors.Transparent));
                btn.Resources.SetResource("ButtonBackgroundPressed", new SolidColorBrush(Microsoft.UI.Colors.Transparent));
                Grid.SetColumn(btn, col);
                typeCols.Children.Add(btn);
                return btn;
            }
            var restTabBtn = MakeTypeTab("休息", 0);
            var workTabBtn = MakeTypeTab("上班", 1);
            typeHost.Children.Add(typeThumb);
            typeHost.Children.Add(typeCols);
            typeTrack.Child = typeHost;

            void SyncTypeSeg(bool animate)
            {
                if (restTabBtn.Content is TextBlock rt) rt.Foreground = !adjustIsWorkday ? inkBrush : subInkBrush;
                if (workTabBtn.Content is TextBlock wt) wt.Foreground = adjustIsWorkday ? inkBrush : subInkBrush;
                double w = typeHost.ActualWidth;
                if (w > 10)
                {
                    double half = Math.Max(0, (w - 3) / 2.0);
                    typeThumb.Width = half;
                    typeThumb.TranslationTransition = animate && animationSettings.AnimationsEnabled ? typeThumbSlide : null;
                    typeThumb.Translation = new System.Numerics.Vector3(adjustIsWorkday ? (float)(half + 3.0) : 0f, 0f, 0f);
                }
            }
            restTabBtn.Click += (_, __) => { if (!adjustIsWorkday) return; adjustIsWorkday = false; SyncTypeSeg(animate: true); };
            workTabBtn.Click += (_, __) => { if (adjustIsWorkday) return; adjustIsWorkday = true; SyncTypeSeg(animate: true); };
            typeHost.Loaded += (_, __) => SyncTypeSeg(animate: false);
            typeHost.SizeChanged += (_, __) => SyncTypeSeg(animate: false);
            SyncTypeSeg(animate: false);
            Grid.SetRow(typeTrack, 1); Grid.SetColumn(typeTrack, 0); adjustGrid.Children.Add(typeTrack);

            var add = new Button { Content = "应用安排", Height = 36, FontSize = 13.5, FontFamily = AppTypography.Ui, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(9), Background = footerSaveBgBrush, Foreground = footerSaveFgBrush, FontWeight = Microsoft.UI.Text.FontWeights.Medium, HorizontalAlignment = HorizontalAlignment.Stretch };
            add.Resources.SetResource("ButtonBackgroundPointerOver", footerSaveHoverBrush);
            add.Resources.SetResource("ButtonBackgroundPressed", footerSavePressedBrush);
            add.Resources.SetResource("ButtonForegroundPointerOver", add.Foreground);
            add.Resources.SetResource("ButtonForegroundPressed", add.Foreground);
            var adjErr = new TextBlock { Foreground = new SolidColorBrush(Microsoft.UI.Colors.IndianRed), FontSize = 12, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
            add.Click += (_, __) =>
            {
                adjErr.Visibility = Visibility.Collapsed;
                if (!from.Date.HasValue || !to.Date.HasValue) { adjErr.Text = "请选择开始和结束日期。"; adjErr.Visibility = Visibility.Visible; return; }
                DateTime a = from.Date.Value.Date, b = to.Date.Value.Date;
                if (b < a || (b - a).Days >= 366) { adjErr.Text = "结束日期不能早于开始日期，最多 366 天。"; adjErr.Visibility = Visibility.Visible; return; }
                if (b < DateTime.Today) { adjErr.Text = "请选择今天或之后的日期。"; adjErr.Visibility = Visibility.Visible; return; }
                // Ranges touching the past start today; earlier days were auto-cleaned.
                if (a < DateTime.Today) a = DateTime.Today;
                for (DateTime d = a; d <= b; d = d.AddDays(1))
                {
                    string key = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    adjustments.RemoveAll(x => x.Date == key);
                    adjustments.Add(new OffWorkWidget.DateAdjustment { Date = key, IsWorkday = adjustIsWorkday });
                    if (d == DateTime.MaxValue.Date) break;
                }
                MarkFormDirty();
                RenderAdjustments();
            };
            Grid.SetRow(add, 1); Grid.SetColumn(add, 1); adjustGrid.Children.Add(add);
            adjustmentBody.Children.Add(adjustGrid);
            adjustmentBody.Children.Add(adjErr);
            adjustmentBody.Children.Add(adjustmentRows);
            adjustmentGroup.Children.Add(adjustmentReveal);
            panel.Children.Add(adjustmentGroup);
            RenderAdjustments();

            return panel;
        }
    }
}
