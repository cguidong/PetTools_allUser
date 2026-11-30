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
}
