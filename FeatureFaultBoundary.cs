using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace OffWorkWidget.WinUI;

// A failed optional feature stays disabled for this process. Core/fatal errors
// are never marked handled by a global XAML exception hook.
internal sealed class FeatureFaultBoundary
{
    readonly Action<Exception> report;
    internal bool IsOpen { get; private set; }
    internal FeatureFaultBoundary(Action<Exception> report) => this.report = report;

    internal bool TryRun(Action action)
    {
        if (IsOpen) return false;
        try { action(); return true; }
        catch (Exception error) when (IsRecoverable(error)) { Trip(error); return false; }
    }

    internal bool TryRun(EventHandler<object> action, object? sender, object args)
    {
        if (IsOpen) return false;
        try { action(sender, args); return true; }
        catch (Exception error) when (IsRecoverable(error)) { Trip(error); return false; }
    }

    void Trip(Exception error)
    {
        IsOpen = true;
        try { report(error); }
        catch (Exception reportingError) when (IsRecoverable(reportingError))
        { Debug.WriteLine(reportingError); }
    }

    internal void Fail(Exception error)
    {
        if (!IsRecoverable(error)) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        if (!IsOpen) Trip(error);
    }

    internal static bool IsRecoverable(Exception error)
    {
        if (error is OutOfMemoryException or StackOverflowException or AccessViolationException or SEHException) return false;
        if (error is AggregateException aggregate)
        {
            foreach (var inner in aggregate.InnerExceptions) if (!IsRecoverable(inner)) return false;
        }
        return error.InnerException == null || IsRecoverable(error.InnerException);
    }
}
