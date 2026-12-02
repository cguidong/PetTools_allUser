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
    ShadowTextHost WrapStatShadow(TextBlock text, bool isValue)
    {
        var host = new ShadowTextHost(text);
        statShadowHosts.Add((host, isValue));
        return host;
    }

    StackPanel Stat(string title, TextBlock value)
    {
        var panel = new StackPanel { Spacing = 5 };
        var heading = new TextBlock { Text = title, FontFamily = AppTypography.Ui, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = statsForeground };
        statTitles.Add(heading); panel.Children.Add(WrapStatShadow(heading, isValue: false));
        value.FontSize = 20; value.FontFamily = AppTypography.Numeric; value.FontWeight = Microsoft.UI.Text.FontWeights.Medium; value.Foreground = statsForeground;
        panel.Children.Add(new Border { Child = WrapStatShadow(value, isValue: true) });
        return panel;
    }

    void UpdateStatsPager()
    {
        if (statsCorePages.Count == 0) return;
        var allWishes = ValidWishes();
        bool wishEnabledNow = previewWishes.HasValue ? previewWishes.Value.Enabled : settings.WishEnabled;
        string wishAllocNow = previewWishes.HasValue ? previewWishes.Value.Allocation : settings.WishAllocation;
        decimal wishPool = allWishes.Count == 0 ? 0 : Logic.WishPool(DateTime.Now, settings);
        var wishProgress = Logic.AllocateWishProgress(allWishes, wishAllocNow, wishPool);
        if (!previewWishes.HasValue) UpdateWishCompletion(allWishes, wishProgress);
        // Fully funded wishes leave the card; their target stays consumed so the
        // remaining pool is not reused. Settings keeps them as 已达成.
        var wishes = new System.Collections.Generic.List<WishEntry>();
        decimal visiblePool = wishPool;
        for (int i = 0; i < allWishes.Count; i++)
        {
            var wish = allWishes[i];
            if (wish.Target > 0 && wishProgress[i] >= wish.Target - .005m)
            {
                visiblePool -= Math.Min(wish.Target, wishProgress[i]);
                continue;
            }
            wishes.Add(wish);
        }
        if (visiblePool < 0) visiblePool = 0;
        bool inCustomGoal = TryGetCustomGoal(DateTime.Now, out _, out _, out _);
        statsWishCount = (wishEnabledNow && !EffectiveStealthMode && !inCustomGoal) ? Math.Min(wishes.Count, wishPagePanels.Count) : 0;
        bool wanted = statsWishCount > 0;
        bool busy = statsPageAnimating || statsDragging || statsDragSettling;
        if (wanted && !busy) UpdateWishPageValues(wishes, visiblePool);
        if (wanted != statsWishMode)
        {
            if (wanted) EnterWishPager();
            else ExitWishPager();
        }
        if (!wanted || busy) return;

        string signature = "";
        for (int i = 0; i < statsWishCount; i++) signature += wishes[i].Name + "|" + wishes[i].Target.ToString(CultureInfo.InvariantCulture) + ";";
        if (signature != statsWishSignature || statsPageItems.Count == 0)
        {
            statsWishSignature = signature;
            RewireStatsPages(reset: statsPageItems.Count == 0);
        }
    }

    void EnterWishPager()
    {
        statsWishMode = true;
        statsPages.Interactive = true;
        statsLayout.Interactive = true;
        StopStatsPageAnimation();
        statsRow.HorizontalAlignment = HorizontalAlignment.Stretch;
        statsRow.VerticalAlignment = VerticalAlignment.Stretch;
        salaryArea.Visibility = settings.ShowSalaryLayout ? Visibility.Visible : Visibility.Collapsed;
        statsRow.ColumnDefinitions[2].Width = (settings.ShowSalaryLayout && !EffectiveStealthMode) ? new GridLength(1.32, GridUnitType.Star) : new GridLength(0);
        statsPageIndex = 0;
        statsDots.Visibility = Visibility.Visible;
        RewireStatsPages(reset: true);
        SynchronizeStatsGeometry();
    }

    void ExitWishPager()
    {
        statsWishMode = false;
        statsPages.Interactive = false;
        statsLayout.Interactive = false;
        StopStatsPageAnimation();
        statsWishSignature = "";
        statsWishCount = 0;
        statsRow.Opacity = 1; statsRow.IsHitTestVisible = true;
        if (statsRow.RenderTransform is CompositeTransform transform)
        {
            transform.TranslateY = 0;
            transform.ScaleX = transform.ScaleY = 1;
        }
        foreach (var page in wishPagePanels) { page.Opacity = 0; page.IsHitTestVisible = false; }
        salaryArea.Visibility = settings.ShowSalaryLayout ? Visibility.Visible : Visibility.Collapsed;
        salaryArea.Opacity = 1;
        statsRow.ColumnDefinitions[2].Width = (settings.ShowSalaryLayout && !EffectiveStealthMode) ? new GridLength(1.32, GridUnitType.Star) : new GridLength(0);
        statsPageItems.Clear(); statsPageItems.Add(statsRow);
        statsAvailablePages = 1; statsPageIndex = 0;
        statsDots.Children.Clear(); statsDotShapes.Clear(); statsDots.Visibility = Visibility.Collapsed;
        SynchronizeStatsGeometry();
    }

    void UpdateWishPageValues(System.Collections.Generic.List<WishEntry> wishes, decimal pool)
    {
        string wishAllocNow = previewWishes.HasValue ? previewWishes.Value.Allocation : settings.WishAllocation;
        var progressByWish = Logic.AllocateWishProgress(wishes, wishAllocNow, pool);
        for (int i = 0; i < statsWishCount && i < wishes.Count; i++)
        {
            var wish = wishes[i];
            string fullName = string.IsNullOrWhiteSpace(wish.Name) ? "小心愿" : wish.Name.Trim();
            string displayName = fullName.Length > 5 ? Logic.TruncateSafe(fullName, 5) + "…" : fullName;
            if (wishPageNames[i].Text != displayName) wishPageNames[i].Text = displayName;
            decimal target = Math.Max(0, wish.Target);
            decimal progress = i < progressByWish.Length ? progressByWish[i] : 0;
            int percent = target > 0 ? (int)Math.Floor(progress / target * 100) : 0;
            decimal dailyWage = settings.WorkDays > 0 ? settings.Salary / settings.WorkDays : 0;
            decimal remain = Math.Max(0, target - progress);
            string eta = dailyWage > 0 && remain > 0 ? $"\n预计还需约 {Logic.RemainingWorkdays(remain, dailyWage):0} 个工作日" : "";
            string richTip = $"{fullName}\n已累计：¥{progress:N0} / ¥{target:N0}（{percent}%）{eta}";
            if (!Equals(ToolTipService.GetToolTip(wishPagePanels[i]), richTip)) ToolTipService.SetToolTip(wishPagePanels[i], richTip);
            string text = percent.ToString(CultureInfo.InvariantCulture) + "%";
            if (wishPagePercents[i].Text != text) wishPagePercents[i].Text = text;
            var fillWidth = new GridLength(percent, GridUnitType.Star);
            if (!wishBarFillColumns[i].Width.Equals(fillWidth)) wishBarFillColumns[i].Width = fillWidth;
            var restWidth = new GridLength(100 - percent, GridUnitType.Star);
            if (!wishBarRestColumns[i].Width.Equals(restWidth)) wishBarRestColumns[i].Width = restWidth;
        }
    }

    void RewireStatsPages(bool reset)
    {
        statsPageItems.Clear();
        statsPageItems.Add(statsRow);
        for (int i = 0; i < statsWishCount; i++) statsPageItems.Add(wishPagePanels[i]);
        statsAvailablePages = statsPageItems.Count;
        foreach (var page in wishPagePanels)
            if (!statsPageItems.Contains(page)) { page.Opacity = 0; page.IsHitTestVisible = false; }
        RebuildStatsDots(statsAvailablePages);
        if (reset || statsPageIndex >= statsAvailablePages) statsPageIndex = 0;
        ShowStatsPage(statsPageIndex, animate: false);
    }

    void RebuildStatsDots(int count)
    {
        statsDots.Children.Clear(); statsDotShapes.Clear();
        statsDotActiveIndex = -1;
        if (count <= 1) { statsDots.Visibility = Visibility.Collapsed; return; }
        statsDots.Visibility = Visibility.Visible;
        for (int i = 0; i < count; i++)
        {
            var dot = new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Fill = statsForeground, Opacity = .3, IsHitTestVisible = false,
                RenderTransformOrigin = new Point(.5, .5), RenderTransform = new CompositeTransform()
            };
            statsDotShapes.Add(dot); statsDots.Children.Add(dot);
        }
        ApplyDotTypography();
        UpdateStatsDotState();
    }

    void ApplyDotTypography()
    {
        int count = statsDotShapes.Count;
        if (count == 0) return;
        double scale = PhysicalScale, dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
        double Size(double logical) => Math.Round(logical * scale * dpi) / dpi;
        double size = count > 8 ? 3.4 : count > 5 ? 4.4 : 5.2;
        double gap = count > 8 ? 3.0 : 4.8;
        statsDots.Width = Size(8);
        statsDots.Spacing = Size(gap);
        statsDots.Margin = new Thickness(Size(4), 0, 0, 0);
        foreach (var dot in statsDotShapes) { dot.Width = dot.Height = Size(size); dot.HorizontalAlignment = HorizontalAlignment.Center; }
    }

    bool statsDotBreathingHintPlayed;

    bool TryPlayFirstStatsDotBreathingHint()
    {
        if (statsDotBreathingHintPlayed || statsAvailablePages <= 1 || statsDotShapes.Count == 0 || !uiSettings.AnimationsEnabled)
            return false;
        if (privacy.StatsDotBreathingHintShown)
        {
            statsDotBreathingHintPlayed = true;
            return false;
        }
        statsDotBreathingHintPlayed = true;
        MarkStatsHintInBackground();

        statsDotHoverStory?.Stop();
        var story = new Storyboard();
        var halfDur = new Duration(TimeSpan.FromMilliseconds(460));
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
        for (int i = 0; i < statsDotShapes.Count; i++)
        {
            var dot = statsDotShapes[i];
            double baseOp = i == statsPageIndex ? 0.88 : 0.36;
            double peakOp = 1.0;
            var opAnim = new DoubleAnimation
            {
                From = baseOp, To = peakOp, Duration = halfDur,
                AutoReverse = true, RepeatBehavior = new RepeatBehavior(2),
                EasingFunction = ease
            };
            Storyboard.SetTarget(opAnim, dot);
            Storyboard.SetTargetProperty(opAnim, "Opacity");
            story.Children.Add(opAnim);
            if (dot.RenderTransform is CompositeTransform dt)
            {
                var sx = new DoubleAnimation
                {
                    From = 1.0, To = 1.42, Duration = halfDur,
                    AutoReverse = true, RepeatBehavior = new RepeatBehavior(2),
                    EasingFunction = ease
                };
                var sy = new DoubleAnimation
                {
                    From = 1.0, To = 1.42, Duration = halfDur,
                    AutoReverse = true, RepeatBehavior = new RepeatBehavior(2),
                    EasingFunction = ease
                };
                Storyboard.SetTarget(sx, dt); Storyboard.SetTargetProperty(sx, "ScaleX");
                Storyboard.SetTarget(sy, dt); Storyboard.SetTargetProperty(sy, "ScaleY");
                story.Children.Add(sx); story.Children.Add(sy);
            }
        }
        story.Completed += (_, __) =>
        {
            if (statsDotHoverStory == story)
            {
                story.Stop();
                statsDotHoverStory = null;
                UpdateStatsDotState();
            }
        };
        statsDotHoverStory = story;
        story.Begin();
        return true;
    }

    void UpdateStatsDotState()
    {
        statsDotHoverStory?.Stop();
        if (uiSettings.AnimationsEnabled && statsDotShapes.Count > 0)
        {
            var story = new Storyboard();
            var dur = new Duration(TimeSpan.FromMilliseconds(160));
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            for (int i = 0; i < statsDotShapes.Count; i++)
            {
                var dot = statsDotShapes[i];
                double targetOpacity = i == statsPageIndex ? 1.0 : (statsHovered ? .76 : .34);
                var opAnim = new DoubleAnimation { To = targetOpacity, Duration = dur, EasingFunction = ease };
                Storyboard.SetTarget(opAnim, dot); Storyboard.SetTargetProperty(opAnim, "Opacity");
                story.Children.Add(opAnim);
                if (dot.RenderTransform is CompositeTransform dt && i != statsPageIndex)
                {
                    double targetScale = statsHovered ? 1.24 : 1.0;
                    var sx = new DoubleAnimation { To = targetScale, Duration = dur, EasingFunction = ease };
                    var sy = new DoubleAnimation { To = targetScale, Duration = dur, EasingFunction = ease };
                    Storyboard.SetTarget(sx, dt); Storyboard.SetTargetProperty(sx, "ScaleX");
                    Storyboard.SetTarget(sy, dt); Storyboard.SetTargetProperty(sy, "ScaleY");
                    story.Children.Add(sx); story.Children.Add(sy);
                }
            }
            statsDotHoverStory = story;
            story.Begin();
        }
        else
        {
            for (int i = 0; i < statsDotShapes.Count; i++)
            {
                statsDotShapes[i].Opacity = i == statsPageIndex ? (statsHovered ? 1.0 : .95) : (statsHovered ? .55 : .3);
                if (statsDotShapes[i].RenderTransform is CompositeTransform dt && i != statsPageIndex)
                    dt.ScaleX = dt.ScaleY = statsHovered ? 1.15 : 1.0;
            }
        }
        if (statsDotActiveIndex != statsPageIndex)
        {
            statsDotActiveIndex = statsPageIndex;
            PopStatsDot(statsPageIndex);
        }
    }

    void PopStatsDot(int index)
    {
        if (index < 0 || index >= statsDotShapes.Count) return;
        if (statsDotShapes[index].RenderTransform is not CompositeTransform transform) return;
        transform.ScaleX = transform.ScaleY = 1;
        if (!uiSettings.AnimationsEnabled) return;
        var story = new Storyboard();
        AddDotPop(story, transform, "ScaleX");
        AddDotPop(story, transform, "ScaleY");
        statsDotStory?.Stop();
        statsDotStory = story;
        story.Begin();
    }

    static void AddDotPop(Storyboard story, CompositeTransform target, string property)
    {
        var animation = new DoubleAnimationUsingKeyFrames();
        animation.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.Zero), Value = 1 });
        animation.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(90)), Value = 1.25, EasingFunction = new SineEase { EasingMode = EasingMode.EaseOut } });
        animation.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(320)), Value = 1, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        story.Children.Add(animation);
    }

    static CompositeTransform PagerTransform(FrameworkElement page)
    {
        if (page.RenderTransform is CompositeTransform transform) return transform;
        transform = new CompositeTransform();
        page.RenderTransform = transform;
        page.RenderTransformOrigin = new Point(.5, .5);
        return transform;
    }

    void StopStatsPageAnimation()
    {
        statsPageStory?.Stop(); statsPageStory = null;
        statsDragStory?.Stop(); statsDragStory = null;
        statsPageAnimating = false; statsPageQueued = -1; statsPageQueuedDirection = 0; statsPagePending = -1;
        statsDragging = false; statsDragSettling = false;
        statsDragDirection = 0; statsDragAdjacent = -1; statsDragOffset = 0; statsDragMoved = false;
    }

    double StatsPagePitch => Math.Max(20, statsPages.ActualHeight) + 8 * PhysicalScale;

    void UpdateStatsPageClip()
    {
        statsPageClip.Rect = new Rect(0, 0, Math.Max(0, statsPages.ActualWidth), Math.Max(0, statsPages.ActualHeight));
    }

    void ResetStatsPageVisual(FrameworkElement page)
    {
        var transform = PagerTransform(page);
        transform.TranslateY = 0; transform.ScaleX = transform.ScaleY = 1;
        page.Opacity = 0; page.IsHitTestVisible = false;
    }

    void NormalizeStatsPages()
    {
        foreach (var page in statsPageItems) ResetStatsPageVisual(page);
        if (statsPageIndex >= 0 && statsPageIndex < statsPageItems.Count)
        {
            var current = statsPageItems[statsPageIndex];
            current.Opacity = 1; current.IsHitTestVisible = true;
        }
    }

    void BeginStatsDrag()
    {
        StopStatsPageAnimation();
        statsDragStory?.Stop(); statsDragStory = null;
        statsDragSettling = false;
        statsDragCurrent = statsPageIndex;
        statsDragAdjacent = -1; statsDragDirection = 0; statsDragOffset = 0; statsDragMoved = false;
        UpdateStatsPageClip();
        NormalizeStatsPages();
        var current = statsPageItems[statsDragCurrent];
        current.Opacity = 1; current.IsHitTestVisible = false;
    }

    void UpdateStatsDrag(double y)
    {
        int count = statsAvailablePages;
        if (count <= 1) return;
        double pitch = StatsPagePitch;
        double dy = Math.Clamp(y - statsDragStartY, -pitch, pitch);
        statsDragOffset = dy;
        if (Math.Abs(dy) > 4) statsDragMoved = true;
        int direction = dy < 0 ? -1 : dy > 0 ? 1 : 0;
        if (direction != statsDragDirection)
        {
            if (statsDragAdjacent >= 0 && statsDragAdjacent < statsPageItems.Count)
                ResetStatsPageVisual(statsPageItems[statsDragAdjacent]);
            statsDragDirection = direction;
            statsDragAdjacent = direction == 0 ? -1 : (statsDragCurrent + (direction < 0 ? 1 : -1) + count) % count;
            if (statsDragAdjacent >= 0)
            {
                var adjacentPage = statsPageItems[statsDragAdjacent];
                adjacentPage.Opacity = 1; adjacentPage.IsHitTestVisible = false;
            }
        }
        var current = statsPageItems[statsDragCurrent];
        var currentTransform = PagerTransform(current);
        currentTransform.TranslateY = dy; currentTransform.ScaleX = currentTransform.ScaleY = 1;
        current.Opacity = 1; current.IsHitTestVisible = false;
        if (statsDragAdjacent >= 0)
        {
            var adjacentPage = statsPageItems[statsDragAdjacent];
            var adjacentTransform = PagerTransform(adjacentPage);
            adjacentTransform.TranslateY = dy - direction * pitch;
            adjacentTransform.ScaleX = adjacentTransform.ScaleY = 1;
            adjacentPage.Opacity = 1; adjacentPage.IsHitTestVisible = false;
        }
    }

    void EndStatsDragRelease(Pointer? pointer, bool allowClick, int clickDirection = 0)
    {
        if (!statsDragging) return;
        statsDragging = false;
        if (pointer != null) card.ReleasePointerCapture(pointer);
        if (statsAvailablePages <= 1) { NormalizeStatsPages(); return; }
        if (!statsDragMoved)
        {
            NormalizeStatsPages();
            if (allowClick) ShowStatsPage(statsPageIndex + (clickDirection == 0 ? 1 : clickDirection), true);
            return;
        }
        double pitch = StatsPagePitch;
        bool commit = statsDragAdjacent >= 0 && Math.Abs(statsDragOffset) >= pitch * .3;
        int target = commit ? statsDragAdjacent : statsDragCurrent;
        var current = statsPageItems[statsDragCurrent];
        var currentTransform = PagerTransform(current);
        var adjacent = statsDragAdjacent >= 0 ? statsPageItems[statsDragAdjacent] : null;
        var adjacentTransform = adjacent != null ? PagerTransform(adjacent) : null;
        double currentTarget = commit ? (statsDragDirection < 0 ? -pitch : pitch) : 0;
        double adjacentTarget = commit ? 0 : (statsDragDirection < 0 ? pitch : -pitch);
        var story = new Storyboard();
        var ease = new QuinticEase { EasingMode = EasingMode.EaseOut };
        var currentAnimation = new DoubleAnimation { From = currentTransform.TranslateY, To = currentTarget, Duration = new Duration(TimeSpan.FromMilliseconds(commit ? 340 : 240)), EasingFunction = ease };
        Storyboard.SetTarget(currentAnimation, currentTransform); Storyboard.SetTargetProperty(currentAnimation, "TranslateY"); story.Children.Add(currentAnimation);
        if (adjacentTransform != null)
        {
            var adjacentAnimation = new DoubleAnimation { From = adjacentTransform.TranslateY, To = adjacentTarget, Duration = new Duration(TimeSpan.FromMilliseconds(commit ? 340 : 240)), EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseOut } };
            Storyboard.SetTarget(adjacentAnimation, adjacentTransform); Storyboard.SetTargetProperty(adjacentAnimation, "TranslateY"); story.Children.Add(adjacentAnimation);
        }
        statsDragStory = story; statsDragSettling = true;
        story.Completed += (_, __) =>
        {
            statsDragStory = null; statsDragSettling = false;
            if (disposed || statsPageItems.Count == 0) return;
            foreach (var page in statsPageItems) ResetStatsPageVisual(page);
            int safeIndex = Math.Clamp(commit ? target : statsDragCurrent, 0, statsPageItems.Count - 1);
            var visible = statsPageItems[safeIndex];
            visible.Opacity = 1; visible.IsHitTestVisible = true;
            if (commit) { statsPageIndex = safeIndex; UpdateStatsDotState(); }
            statsDragDirection = 0; statsDragAdjacent = -1; statsDragOffset = 0; statsDragMoved = false;
        };
        story.Begin();
    }

    void ShowStatsPage(int index, bool animate, int direction = 0)
    {
        if (statsDragging || statsDragSettling) return;
        int count = statsAvailablePages;
        if (count <= 0) return;
        index = ((index % count) + count) % count;
        statsDragStory?.Stop(); statsDragStory = null;
        UpdateStatsPageClip();
        if (!animate || !uiSettings.AnimationsEnabled)
        {
            StopStatsPageAnimation();
            for (int i = 0; i < count; i++)
            {
                var page = statsPageItems[i];
                var transform = PagerTransform(page);
                page.Opacity = i == index ? 1 : 0;
                page.IsHitTestVisible = i == index;
                transform.TranslateY = 0; transform.ScaleX = transform.ScaleY = 1;
            }
            statsPageIndex = index; UpdateStatsDotState(); return;
        }
        if (statsPageAnimating) { statsPageQueued = index; statsPageQueuedDirection = direction; return; }
        if (index == statsPageIndex) { UpdateStatsDotState(); return; }
        var outgoing = statsPageItems[statsPageIndex];
        var incoming = statsPageItems[index];
        int step = direction != 0 ? Math.Sign(direction) : index > statsPageIndex ? 1 : -1;
        if (direction == 0)
        {
            if (index == 0 && statsPageIndex != 0) step = -1;
            else if (statsPageIndex == 0 && index == count - 1) step = -1;
        }
        GlassProfile.Event($"stats-page {statsPageIndex}->{index} step={step} count={count} direction={direction}");
        double pitch = StatsPagePitch;
        for (int i = 0; i < count; i++)
        {
            var page = statsPageItems[i];
            if (page == outgoing || page == incoming) continue;
            ResetStatsPageVisual(page);
        }
        var outTransform = PagerTransform(outgoing);
        var inTransform = PagerTransform(incoming);
        outTransform.TranslateY = 0; outTransform.ScaleX = outTransform.ScaleY = 1;
        inTransform.TranslateY = step > 0 ? pitch : -pitch; inTransform.ScaleX = inTransform.ScaleY = 1;
        outgoing.Opacity = 1; outgoing.IsHitTestVisible = false;
        incoming.Opacity = 1; incoming.IsHitTestVisible = false;
        var story = new Storyboard();
        var slideOut = new DoubleAnimation { From = 0, To = step > 0 ? -pitch : pitch, Duration = new Duration(TimeSpan.FromMilliseconds(380)), EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseInOut } };
        Storyboard.SetTarget(slideOut, outTransform); Storyboard.SetTargetProperty(slideOut, "TranslateY"); story.Children.Add(slideOut);
        var slideIn = new DoubleAnimation { From = step > 0 ? pitch : -pitch, To = 0, Duration = new Duration(TimeSpan.FromMilliseconds(380)), EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseInOut } };
        Storyboard.SetTarget(slideIn, inTransform); Storyboard.SetTargetProperty(slideIn, "TranslateY"); story.Children.Add(slideIn);
        statsPageStory = story; statsPageAnimating = true; statsPagePending = index;
        story.Completed += (_, __) =>
        {
            outgoing.Opacity = 0; outTransform.TranslateY = 0;
            incoming.Opacity = 1; inTransform.TranslateY = 0; incoming.IsHitTestVisible = true;
            statsPageIndex = index; statsPageAnimating = false; statsPageStory = null; statsPagePending = -1;
            UpdateStatsDotState();
            int queued = statsPageQueued, queuedDirection = statsPageQueuedDirection;
            statsPageQueued = -1; statsPageQueuedDirection = 0;
            if (queued >= 0 && queued != statsPageIndex) ShowStatsPage(queued, animate: true, direction: queuedDirection);
        };
        story.Begin();
    }

    void OnStatsPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (disposed || exiting || !statsWishMode) return;
        if (statsDragging || statsDragSettling) { e.Handled = true; return; }
        int delta = e.GetCurrentPoint(stats).Properties.MouseWheelDelta;
        if (delta == 0) return;
        int current = statsPageAnimating && statsPagePending >= 0 ? statsPagePending : statsPageIndex;
        int direction = delta < 0 ? 1 : -1;
        ShowStatsPage(current + direction, animate: true, direction);
        e.Handled = true;
    }

}
