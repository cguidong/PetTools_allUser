using System;
using System.Runtime.InteropServices;

namespace OffWorkWidget.WinUI;

internal static class StoreEnvironment
{
    const int AppModelErrorNoPackage = 15700;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, char[]? packageFullName);

    internal static bool IsPackaged { get; } = DetectPackaged();

    static bool DetectPackaged()
    {
        try
        {
            uint len = 0;
            int rc = GetCurrentPackageFullName(ref len, null);
            return rc != AppModelErrorNoPackage;
        }
        catch
        {
            return false;
        }
    }
}
