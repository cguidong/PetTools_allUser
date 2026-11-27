using System;

namespace OffWorkWidget.WinUI;

internal static class Koi3DInteractionSelection
{
    // Pick uniformly from the other fish; a single-fish tank always uses its only koi.
    internal static int ChooseFish(int count, int previous, float sample)
    {
        if (count <= 1) return 0;
        bool excludePrevious = previous >= 0 && previous < count;
        int choices = excludePrevious ? count - 1 : count;
        int index = Math.Min(choices - 1, (int)(Math.Clamp(sample, 0f, 1f) * choices));
        return excludePrevious && index >= previous ? index + 1 : index;
    }
}
