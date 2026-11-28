using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Win32;
using Windows.ApplicationModel;

namespace OffWorkWidget.WinUI;

internal static class StartupRegistration
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "OffWorkWidget";
    const string StoreTaskId = "YouPanStartupTask";

    internal static bool IsEnabled()
    {
        if (StoreEnvironment.IsPackaged)
        {
            var task = GetStoreStartupTaskAsync().GetAwaiter().GetResult();
            return task.State is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;
        }

        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string command
            && string.Equals(command, Command(), StringComparison.OrdinalIgnoreCase);
    }

    internal static async Task<bool> IsEnabledAsync()
    {
        if (StoreEnvironment.IsPackaged)
        {
            var task = await GetStoreStartupTaskAsync().ConfigureAwait(false);
            return task.State is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;
        }
        return IsEnabled();
    }

    static async Task<StartupTask> GetStoreStartupTaskAsync()
    {
        try
        {
            return await StartupTask.GetAsync(StoreTaskId).AsTask().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new IOException("无法读取系统启动项设置。", ex);
        }
    }

    static string Command()
    {
        string path = Environment.ProcessPath ?? throw new IOException("无法确定当前程序的位置。");
        if (!File.Exists(path)) throw new FileNotFoundException("当前程序文件不存在。", path);
        string command = "\"" + path + "\"";
        if (command.Length > 260) throw new IOException("程序路径过长，请将程序移到较短的目录后再开启开机启动。");
        return command;
    }

    internal static void RepairPathIfNeeded()
    {
        if (StoreEnvironment.IsPackaged) return;

        using var key = Registry.CurrentUser.OpenSubKey(RunKey, true);
        if (key?.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string command) return;
        // Only heal our own value; leave unrelated startup entries untouched.
        if (command.IndexOf("OffWorkWidget.WinUI.exe", StringComparison.OrdinalIgnoreCase) < 0) return;
        string expected = Command();
        if (!string.Equals(command, expected, StringComparison.OrdinalIgnoreCase))
            key.SetValue(ValueName, expected, RegistryValueKind.String);
    }

    internal static void SetEnabled(bool enabled)
    {
        SetEnabledAsync(enabled).GetAwaiter().GetResult();
    }

    internal static async Task SetEnabledAsync(bool enabled)
    {
        if (StoreEnvironment.IsPackaged)
        {
            var task = await GetStoreStartupTaskAsync().ConfigureAwait(false);
            if (enabled)
            {
                var state = await task.RequestEnableAsync().AsTask().ConfigureAwait(false);
                if (state == StartupTaskState.DisabledByUser)
                    throw new IOException("已在系统“设置 → 应用 → 启动”中禁用，请前往系统设置重新开启。");
                if (state == StartupTaskState.DisabledByPolicy)
                    throw new IOException("当前系统策略限制，无法开启开机启动。");
            }
            else
            {
                task.Disable();
            }
            return;
        }

        if (enabled)
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, true)
                ?? throw new IOException("无法写入当前用户的启动项。");
            key.SetValue(ValueName, Command(), RegistryValueKind.String);
        }
        else
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, true);
            key?.DeleteValue(ValueName, false);
        }
    }
}
