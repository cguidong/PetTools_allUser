namespace OffWorkWidget.WinUI;

// One shared order token per food drop. Updated only by the simulation worker.
internal sealed class Koi3DFeedingBatch
{
    bool largeFishHasEaten;
    readonly float prioritySeconds;

    internal Koi3DFeedingBatch(bool automatic = false) => prioritySeconds = automatic ? 2.5f : 4f;

    internal bool CanSmallFishEat(bool singleFishMode, float foodAge = 0f)
        => !singleFishMode || largeFishHasEaten || foodAge >= prioritySeconds;
    internal void RecordLargeFishMeal() => largeFishHasEaten = true;
}
