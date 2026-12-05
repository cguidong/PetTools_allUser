using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Windows.Services.Store;

namespace OffWorkWidget.WinUI;

internal static class StoreEnvironment
{
    const int ErrorInsufficientBuffer = 122;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, char[]? packageFullName);

    internal static bool IsPackaged { get; } = DetectPackaged();

    internal static Task<bool> CheckForUpdatesAsync(IntPtr owner, DispatcherQueue dispatcher, CancellationToken ct)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task QueryAsync()
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                var context = StoreContext.GetDefault();
                WinRT.Interop.InitializeWithWindow.Initialize(context, owner);
                var updates = await context.GetAppAndOptionalStorePackageUpdatesAsync().AsTask(ct);
                completion.TrySetResult(updates.Count > 0);
            }
            catch (OperationCanceledException) { completion.TrySetCanceled(ct); }
            catch (Exception ex) { completion.TrySetException(ex); }
        }
        if (!dispatcher.TryEnqueue(() => { _ = QueryAsync(); }))
            completion.TrySetException(new InvalidOperationException("Update dispatcher unavailable."));
        return completion.Task;
    }

    static bool DetectPackaged()
    {
        try
        {
            uint len = 0;
            int rc = GetCurrentPackageFullName(ref len, null);
            return rc == ErrorInsufficientBuffer || rc == 0;
        }
        catch
        {
            return false;
        }
    }
}
