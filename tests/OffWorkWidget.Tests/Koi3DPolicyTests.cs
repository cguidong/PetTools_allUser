using OffWorkWidget.WinUI;
using Xunit;

namespace OffWorkWidget.Tests;

public sealed class Koi3DPolicyTests
{
    [Fact]
    public void HungerPolicy_TransitionsFromNoneToBreachToFollowCursor()
    {
        Assert.Equal(Koi3DHungryMode.None, Koi3DHungerPolicy.ModeAt(hungryHours: 1.5, followHours: 3.0));
        Assert.Equal(Koi3DHungryMode.BreachJump, Koi3DHungerPolicy.ModeAt(hungryHours: 2.0, followHours: 3.0));
        Assert.Equal(Koi3DHungryMode.FollowCursor, Koi3DHungerPolicy.ModeAt(hungryHours: 3.0, followHours: 3.0));
        Assert.Equal(Koi3DHungryMode.None, Koi3DHungerPolicy.ModeAt(hungryHours: 10.0, followHours: 3.0, enabled: false));
    }

    [Fact]
    public void BreachSchedule_HonorsInitialDelayCompletionAndPause()
    {
        var sched = new Koi3DBreachSchedule();
        Assert.False(sched.IsDue(100));

        sched.Enter(100);
        Assert.False(sched.IsDue(100.1));
        Assert.True(sched.IsDue(100.35));

        sched.Completed(100.35, sample: 0.5); // + 240s
        Assert.False(sched.IsDue(300));
        Assert.True(sched.IsDue(341));

        sched.PauseNearby(350);
        Assert.False(sched.IsDue(351));
        Assert.True(sched.IsDue(352.1));
    }

    [Fact]
    public void FeedingBatch_PrioritizesLargeFishBeforeSmallFishInSingleFishMode()
    {
        var batch = new Koi3DFeedingBatch(automatic: false);
        Assert.True(batch.CanSmallFishEat(singleFishMode: false, foodAge: 0f));
        Assert.False(batch.CanSmallFishEat(singleFishMode: true, foodAge: 1.0f));
        Assert.True(batch.CanSmallFishEat(singleFishMode: true, foodAge: 4.0f));

        batch.RecordLargeFishMeal();
        Assert.True(batch.CanSmallFishEat(singleFishMode: true, foodAge: 0.1f));
    }

    [Fact]
    public void ProgressiveMultiFishBreakoutFollowsHourlyScheduleUpToSix()
    {
        // With followHours = 2:
        // Fish 0: 1h breach, 2h follow
        // Fish 1: 3h breach, 4h follow
        // Fish 2: 5h breach, 6h follow
        // ...
        // Fish 5: 11h breach, 12h follow (max 6)
        Assert.Equal(Koi3DHungryMode.None, Koi3DHungerPolicy.SlotModeAt(0, 0.5, 2));
        Assert.Equal(Koi3DHungryMode.BreachJump, Koi3DHungerPolicy.SlotModeAt(0, 1.0, 2));
        Assert.Equal(Koi3DHungryMode.FollowCursor, Koi3DHungerPolicy.SlotModeAt(0, 2.0, 2));

        Assert.Equal(Koi3DHungryMode.None, Koi3DHungerPolicy.SlotModeAt(1, 2.5, 2));
        Assert.Equal(Koi3DHungryMode.BreachJump, Koi3DHungerPolicy.SlotModeAt(1, 3.0, 2));
        Assert.Equal(Koi3DHungryMode.FollowCursor, Koi3DHungerPolicy.SlotModeAt(1, 4.0, 2));

        Assert.Equal(Koi3DHungryMode.BreachJump, Koi3DHungerPolicy.SlotModeAt(5, 11.0, 2));
        Assert.Equal(Koi3DHungryMode.FollowCursor, Koi3DHungerPolicy.SlotModeAt(5, 12.0, 2));
        Assert.Equal(Koi3DHungryMode.None, Koi3DHungerPolicy.SlotModeAt(6, 20.0, 2));

        Assert.Equal(1, Koi3DHungerPolicy.ActiveSlotCount(2.0, 2, availableFishCount: 6));
        Assert.Equal(2, Koi3DHungerPolicy.ActiveSlotCount(3.0, 2, availableFishCount: 6));
        Assert.Equal(2, Koi3DHungerPolicy.ActiveSlotCount(4.0, 2, availableFishCount: 6));
        Assert.Equal(6, Koi3DHungerPolicy.ActiveSlotCount(12.0, 2, availableFishCount: 10));
        Assert.Equal(3, Koi3DHungerPolicy.ActiveSlotCount(12.0, 2, availableFishCount: 3));
        Assert.Equal(0, Koi3DHungerPolicy.ActiveSlotCount(12.0, 2, availableFishCount: 6, enabled: false));
    }
}
