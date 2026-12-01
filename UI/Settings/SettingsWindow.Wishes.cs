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
        Border BuildWishCard()
        {
            var card = new Border { Padding = new Thickness(16, 12, 16, 12) };
            var panel = new StackPanel { Spacing = 12 };
            var header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition());
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var headerLabels = new StackPanel { Spacing = 2 };
            headerLabels.Children.Add(new TextBlock { Text = "我的心愿", FontSize = 14, LineHeight = 24, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center });
            wishSummary = new TextBlock { FontSize = 12.5, Foreground = subInkBrush, TextTrimming = TextTrimming.CharacterEllipsis };
            headerLabels.Children.Add(wishSummary);
            Grid.SetColumn(headerLabels, 0); header.Children.Add(headerLabels);
            wishEnabled = CreateGreenSwitch(current.WishEnabled);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(wishEnabled, "显示我的心愿");
            Grid.SetColumn(wishEnabled, 1); header.Children.Add(wishEnabled);
            panel.Children.Add(header);
            var details = new StackPanel { Spacing = 8 };
            wishDetails = details;
            wishDetailsProgress = current.WishEnabled ? 1 : 0;
            wishDetailsHost = new Border { Child = details, Visibility = current.WishEnabled ? Visibility.Visible : Visibility.Collapsed };
            wishEnabled.Toggled += (_, __) => { ToggleWishDetails(wishEnabled.IsOn); EmitWishPreview(); };
            details.Children.Add(new TextBlock { Text = "进度 = 已攒 + 心愿开始后累计工资", FontSize = 13, Foreground = subInkBrush });
            var allocationRow = new Grid { ColumnSpacing = 8 };
            allocationRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            allocationRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            allocationRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            allocationRow.Children.Add(new TextBlock { Text = "多心愿进度", FontSize = 12.5, Foreground = subInkBrush, VerticalAlignment = VerticalAlignment.Center });
            wishAllocation = new ComboBox
            {
                Height = 34, MinWidth = 128, FontSize = 13,
                Background = inputBackgroundBrush, Foreground = inkBrush,
                BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(8),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            wishAllocation.Items.Add(new ComboBoxItem { Content = "依次完成", Tag = "sequential" });
            wishAllocation.Items.Add(new ComboBoxItem { Content = "平均分配", Tag = "split" });
            wishAllocation.SelectedIndex = current.WishAllocation == "split" ? 1 : 0;
            wishAllocation.SelectionChanged += (_, __) => EmitWishPreview();
            ToolTipService.SetToolTip(wishAllocation, "依次填满 / 平均分配进度");
            Grid.SetColumn(wishAllocation, 1); allocationRow.Children.Add(wishAllocation);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            wishCount = new TextBlock { FontSize = 12.5, Foreground = subInkBrush, VerticalAlignment = VerticalAlignment.Center };
            wishAdd = new Button
            {
                Content = new FontIcon { Glyph = "\uE710", FontSize = 14 },
                Width = 32, Height = 32, MinWidth = 0, Padding = new Thickness(0),
                CornerRadius = new CornerRadius(10),
                Background = inputBackgroundBrush,
                Foreground = inkBrush,
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center
            };
            wishAdd.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
            wishAdd.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
            wishAdd.Resources.SetResource("ButtonBackgroundDisabled", inputBackgroundBrush);
            wishAdd.Resources.SetResource("ButtonForegroundPointerOver", inkBrush);
            wishAdd.Resources.SetResource("ButtonForegroundPressed", inkBrush);
            wishAdd.Resources.SetResource("ButtonForegroundDisabled", subInkBrush);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(wishAdd, "添加心愿");
            wishAdd.Click += (_, __) => { if (wishRows.Count < OffWorkWidget.Logic.MaxWishes) { AddWishRow(new OffWorkWidget.WishEntry(), blank: true); EmitWishPreview(); } };
            actions.Children.Add(wishCount); actions.Children.Add(wishAdd);
            Grid.SetColumn(actions, 2); allocationRow.Children.Add(actions);
            details.Children.Add(allocationRow);
            var labels = new Grid { ColumnSpacing = 6 };
            labels.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.2, GridUnitType.Star) });
            labels.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
            labels.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
            labels.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            string[] labelText = { "心愿名称", "目标（元）", "已攒（元）" };
            for (int i = 0; i < 3; i++)
            {
                var label = new TextBlock { Text = labelText[i], FontSize = 12.5, LineHeight = 18, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, Foreground = subInkBrush, Margin = new Thickness(8, 0, 0, 4) };
                Grid.SetColumn(label, i); labels.Children.Add(label);
            }
            details.Children.Add(labels);
            wishRowsHost = new StackPanel { Spacing = 12 };
            details.Children.Add(wishRowsHost);
            panel.Children.Add(wishDetailsHost);
            card.Child = panel;

            OffWorkWidget.Logic.NormalizeWishes(current);
            achievedWishKeys.Clear();
            if (current.Wishes.Count > 0)
            {
                decimal pool = OffWorkWidget.Logic.WishPool(DateTime.Now, current);
                var progress = OffWorkWidget.Logic.AllocateWishProgress(current.Wishes, current.WishAllocation, pool);
                for (int i = 0; i < current.Wishes.Count && i < progress.Length; i++)
                {
                    var wish = current.Wishes[i];
                    if (wish.Target > 0 && progress[i] >= wish.Target - .005m) achievedWishKeys.Add(WishKey(wish));
                }
            }
            foreach (var wish in current.Wishes) AddWishRow(wish);
            UpdateWishAddState();
            return card;
        }

        void AddWishRow(OffWorkWidget.WishEntry wish, bool blank = false)
        {
            if (wishRows.Count >= OffWorkWidget.Logic.MaxWishes) return;
            var row = new OffWorkWidget.WishEntry { Id = wish.Id, Name = wish.Name ?? "", Target = wish.Target, Saved = wish.Saved };
            var grid = new Grid { ColumnSpacing = 6 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.2, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            var editor = new WishRowEditor
            {
                Id = row.Id,
                Name = CreateInputBox(blank ? "" : row.Name),
                Target = CreateInputBox(blank ? "" : row.Target.ToString(CultureInfo.InvariantCulture)),
                Saved = CreateInputBox(blank ? "" : row.Saved.ToString(CultureInfo.InvariantCulture))
            };
            foreach (var box in new[] { editor.Name, editor.Target, editor.Saved })
            {
                box.MinWidth = 0;
                box.MinHeight = 40;
                box.FontSize = 15;
                box.Padding = new Thickness(9, 7, 9, 7);
                box.TextChanged += (_, __) => EmitWishPreview();
            }
            editor.Name.MaxLength = 8;
            int number = wishRows.Count + 1;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(editor.Name, "心愿名称 " + number);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(editor.Target, "目标金额 " + number + "，元");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(editor.Saved, "已攒金额 " + number + "，元");
            grid.Children.Add(InputFocusShadow.Wrap(editor.Name));
            var targetEditor = InputFocusShadow.Wrap(editor.Target);
            var savedEditor = InputFocusShadow.Wrap(editor.Saved);
            Grid.SetColumn(targetEditor, 1); grid.Children.Add(targetEditor);
            Grid.SetColumn(savedEditor, 2); grid.Children.Add(savedEditor);
            UiTypography.Apply(grid, root.ActualTheme == ElementTheme.Dark);
            editor.Delete = new Button
            {
                Content = new FontIcon { Glyph = "\uE74D", FontSize = 12 },
                Width = 28, Height = 28, MinWidth = 0, Padding = new Thickness(0),
                CornerRadius = new CornerRadius(7),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Foreground = subInkBrush,
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center
            };
            editor.Delete.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
            editor.Delete.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(editor.Delete, "删除心愿 " + number);
            ToolTipService.SetToolTip(editor.Delete, "删除");
            editor.Delete.Click += (_, __) =>
            {
                wishRows.Remove(editor);
                wishRowsHost.Children.Remove(editor.Card);
                RenumberWishRows();
                UpdateWishAddState();
                EmitWishPreview();
            };
            Grid.SetColumn(editor.Delete, 3); grid.Children.Add(editor.Delete);
            var rowContainer = new StackPanel { Spacing = 3 };
            rowContainer.Children.Add(grid);
            if (!blank && achievedWishKeys.Contains(WishKey(wish)))
            {
                editor.Status = new TextBlock
                {
                    Text = "已达成", FontSize = 11.5, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 22, 163, 74)),
                    Margin = new Thickness(9, 0, 0, 0), IsTextScaleFactorEnabled = false
                };
                rowContainer.Children.Add(editor.Status);
            }
            editor.Card = rowContainer;
            wishRows.Add(editor);
            wishRowsHost.Children.Add(editor.Card);
            RenumberWishRows();
            UpdateWishAddState();
        }

        void RenumberWishRows()
        {
            for (int index = 0; index < wishRows.Count; index++)
            {
                var row = wishRows[index];
                int number = index + 1;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row.Name, "心愿名称 " + number);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row.Target, "目标金额 " + number + "，元");
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row.Saved, "已攒金额 " + number + "，元");
                if (row.Delete != null)
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row.Delete, "删除心愿 " + number);
            }
        }

        void EmitWishPreview()
        {
            if (wishEnabled == null) return;
            var list = new List<OffWorkWidget.WishEntry>();
            foreach (var row in wishRows)
            {
                string name = (row.Name.Text ?? "").Trim();
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (!decimal.TryParse((row.Target.Text ?? "").Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal target) || target <= 0) continue;
                decimal saved = 0;
                if (decimal.TryParse((row.Saved.Text ?? "").Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal parsedSaved) && parsedSaved >= 0)
                    saved = parsedSaved;
                list.Add(new OffWorkWidget.WishEntry { Id = row.Id, Name = name, Target = target, Saved = saved });
            }
            string alloc = (wishAllocation?.SelectedItem as ComboBoxItem)?.Tag as string == "split" ? "split" : "sequential";
            MarkFormDirty();
            bridge.PreviewWishes(new WishesPreview(wishEnabled.IsOn, alloc, list));
        }

        void UpdateWishAddState()
        {
            if (wishAdd == null) return;
            wishAdd.IsEnabled = wishRows.Count < OffWorkWidget.Logic.MaxWishes;
            if (wishCount != null) wishCount.Text = wishRows.Count + "/" + OffWorkWidget.Logic.MaxWishes;
            if (wishSummary != null)
                wishSummary.Text = wishRows.Count == 0 ? "暂无心愿" : "共 " + wishRows.Count + " 个心愿";
            ToolTipService.SetToolTip(wishAdd, wishAdd.IsEnabled ? null : "最多 8 个心愿");
        }


    }
}
