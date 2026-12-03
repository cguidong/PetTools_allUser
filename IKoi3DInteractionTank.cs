#nullable enable
using System.Numerics;
namespace OffWorkWidget.WinUI;

internal enum Koi3DExitIntent { BreachJump, FollowCursor }

// The overlay coordinates movement through this port; it does not mutate fish or render state.
internal interface IKoi3DInteractionTank
{
    bool HungryFishAway { get; }
    bool IsFishAway(int fishIndex);
    void GetHungryFishAppearance(out int variant, out float scale);
    void SetHungryFishAway(bool away);
    void SetFishAway(int fishIndex, bool away);
    void RequestBreachApproach(Koi3DExitIntent intent = Koi3DExitIntent.BreachJump);
    bool TryRequestFishBreachApproach(int fishIndex, Koi3DExitIntent intent = Koi3DExitIntent.BreachJump);
    void CancelBreachApproach();
    void CancelFishBreachApproach(int fishIndex);
    bool TryConsumeBreachLaunch(out float normX, out float dirX, out float normY, out float waterNormY);
    bool TryConsumeFishBreachLaunch(int fishIndex, out float normX, out float dirX, out float normY, out float waterNormY);
    void CompleteBreachLanding(float normX, float dirX, Vector2? cursorTarget = null);
    void CompleteFishBreachLanding(int fishIndex, float normX, float dirX, Vector2? cursorTarget = null);
    void GetBreachSurfaceBounds(out float minX, out float maxX);
    void PrepareCursorReturn(float preferredNormX, out float normX, out float normY);
}
