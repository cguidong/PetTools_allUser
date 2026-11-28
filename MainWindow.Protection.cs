using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml.Media;

namespace OffWorkWidget.WinUI;

public sealed partial class MainWindow
{
    FeatureFaultBoundary? effectFaultBoundary;
    readonly Dictionary<EventHandler<object>, EventHandler<object>> protectedEffectFrames = new();
    string? protectedFeatureMessage;
    FeatureFaultBoundary EffectSafety => effectFaultBoundary ??= new FeatureFaultBoundary(DisableFailedEffects);

    async void MarkStatsHintInBackground()
    {
        try { await privacy.WriteAsync(writer => writer.MarkStatsDotBreathingHintShown(), OffWorkWidget.PrivacyStore.Changes.None); }
        catch (Exception error) when (FeatureFaultBoundary.IsRecoverable(error)) { App.RecordFailure(error); }
    }

    EventHandler<object> ProtectEffectFrame(EventHandler<object> callback)
    {
        if (!protectedEffectFrames.TryGetValue(callback, out var safe))
        {
            safe = (sender, args) => EffectSafety.TryRun(callback, sender, args);
            protectedEffectFrames.Add(callback, safe);
        }
        return safe;
    }

    void DisableFailedEffects(Exception error)
    {
        App.RecordEvent("protection: shop effects disabled for this session");
        App.RecordFailure(error);
        // Detach immediately so another frame cannot repeat the failure. XAML
        // teardown happens later, outside the render callback that just failed.
        foreach (var callback in protectedEffectFrames.Values) CompositionTarget.Rendering -= callback;
        protectedFeatureMessage = "特效出现异常，已暂时停用。其他功能可继续使用，重启后可恢复特效。";
        DispatcherQueue.TryEnqueue(() =>
        {
            if (disposed || exiting) return;
            try { ClearAmbientShopEffects(); }
            catch (Exception cleanupError) when (FeatureFaultBoundary.IsRecoverable(cleanupError)) { App.RecordFailure(cleanupError); }
            settingsWindow?.ReportNonFatalFailure(protectedFeatureMessage);
        });
    }
}
