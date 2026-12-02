using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;

namespace OffWorkWidget.WinUI;

public partial class App : Application
{
    private MainWindow? window;
    static readonly object diagnosticGate = new();
    static string DiagnosticFolder => Path.Combine(
        Environment.GetEnvironmentVariable("OFFWORKWIDGET_TEST_DATA") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OffWorkWidget"),
        "diagnostics");
    public App()
    {
        try { Directory.SetCurrentDirectory(AppContext.BaseDirectory); } catch { }
        EnsureInteractiveProcessPriority();
        UnhandledException += (_, e) =>
        {
            var ex = e.Exception;
            if (ex != null)
            {
                RecordFailure(ex);
                string msg = (ex.Message ?? "").Replace('\r', ' ').Replace('\n', ' ');
                if (msg.Length > 200) msg = msg.Substring(0, 200);
                RecordEvent("unhandled-xaml " + ex.GetType().Name + " hr=0x" + ex.HResult.ToString("X8") + " " + msg);
            }
            else
            {
                RecordEvent("unhandled-xaml null");
            }
        };
        // Threads outside the XAML dispatcher do not reach UnhandledException;
        // record them instead of leaving an unexplained process exit.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception error) RecordFailure(error);
            RecordEvent("unhandled-appdomain terminating=" + e.IsTerminating);
        };
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            string detail = e.Exception.InnerException?.ToString() ?? e.Exception.ToString();
            if (detail.Length > 400) detail = detail.Substring(0, 400);
            RecordEvent("unobserved-task " + detail.Replace('\r', ' ').Replace('\n', ' '));
            e.SetObserved();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, __) => RecordEvent("process-exit");
        InitializeComponent();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessPowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll")]
    static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetProcessInformation(IntPtr hProcess, int processInformationClass, ref ProcessPowerThrottlingState processInformation, int processInformationSize);

    internal static void EnsureInteractiveProcessPriority()
    {
        try
        {
            using var proc = System.Diagnostics.Process.GetCurrentProcess();
            if (proc.PriorityClass != System.Diagnostics.ProcessPriorityClass.Normal &&
                proc.PriorityClass != System.Diagnostics.ProcessPriorityClass.AboveNormal)
            {
                proc.PriorityClass = System.Diagnostics.ProcessPriorityClass.Normal;
            }
        }
        catch { }
        try
        {
            // Opt out of Windows 11 EcoQoS / Efficiency Mode & timer-resolution throttling
            // inherited from hidden updaters or installers (PROCESS_POWER_THROTTLING_EXECUTION_SPEED | IGNORE_TIMER_RESOLUTION).
            var state = new ProcessPowerThrottlingState { Version = 1, ControlMask = 0x5, StateMask = 0 };
            SetProcessInformation(GetCurrentProcess(), 4 /* ProcessPowerThrottling */, ref state, Marshal.SizeOf<ProcessPowerThrottlingState>());
        }
        catch { }
    }

    internal static void RecordEvent(string note)
    {
        try
        {
            lock (diagnosticGate)
            {
                string folder = DiagnosticFolder;
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, "lifecycle.log");
                var info = new FileInfo(path);
                if (info.Exists && info.Length > 96 * 1024) File.Delete(path);
                File.AppendAllText(path, DateTime.Now.ToString("O") + " " + note + Environment.NewLine, new System.Text.UTF8Encoding(false));
            }
        }
        catch { }
    }
    internal static void RecordFailure(Exception error)
    {
        try
        {
            lock (diagnosticGate)
            {
                string folder = DiagnosticFolder;
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, "startup-errors.log");
                if (new FileInfo(path) is { Exists: true, Length: > 1024 * 1024 }) File.Delete(path);
                File.AppendAllText(path, DateTime.Now.ToString("O") + Environment.NewLine +
                    "HResult=" + error.HResult.ToString("X8") + Environment.NewLine + error + Environment.NewLine,
                    new System.Text.UTF8Encoding(true));
            }
        }
        catch { }
    }
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try { window=new MainWindow();window.Activate(); }
        catch(Exception ex)
        {
            RecordFailure(ex);
            MessageBox(IntPtr.Zero,"启动失败，诊断已记录到 %LOCALAPPDATA%\\OffWorkWidget\\diagnostics\\startup-errors.log。\n错误代码："+ex.HResult.ToString("X8"),"有盼",0x10);
            Exit();
        }
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int MessageBox(IntPtr owner,string text,string title,uint flags);
}
