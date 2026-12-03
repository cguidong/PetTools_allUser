param(
    [ValidateSet("All", "Win11", "Win10Fallback", "Native", "Warp", "ForcedScreenCapture", "NoWgc", "WarpNoWgc")]
    [string]$Mode = "Native",
    [string]$ExePath = "$PSScriptRoot\..\publish\OffWorkWidget.WinUI.exe",
    [int[]]$Effects = @(0, 13, 23, 25, 26),
    [ValidateRange(30, 6000)][int[]]$Speeds = @(60, 200, 600, 1400, 3000),
    [ValidateRange(1, 100)][int]$Repetitions = 2,
    [string]$ResultDir = (Join-Path $env:TEMP ("YouPan-QA-" + (Get-Date -Format yyyyMMdd-HHmmss) + "-" + $PID)),
    [ValidateRange(35, 2000)][int]$PointerApproachMs = 35,
    [ValidateRange(12, 120)][int]$WidgetDragY = 34,
    [ValidateRange(16, 500)][int]$UiHitchThresholdMs = 100,
    [switch]$DisplayMessageStorm,
    [switch]$CoinJar,
    [switch]$SampleScreen
)

$ErrorActionPreference = "Stop"
$ExePath = (Resolve-Path -LiteralPath $ExePath).Path
if ((Split-Path -Leaf $ExePath) -ne "OffWorkWidget.WinUI.exe") { throw "Specify the widget executable." }
if ((Split-Path -Parent $ExePath) -eq "D:\YouPan") { throw "Specify a separate QA build." }
if ([System.Diagnostics.Process]::GetCurrentProcess().SessionId -eq 0) { throw "An interactive Windows desktop is required." }
$ResultDir = [IO.Path]::GetFullPath($ResultDir)
$tempRoot = [IO.Path]::GetFullPath($env:TEMP).TrimEnd('\') + '\'
if (-not $ResultDir.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase)) { throw "Use a dedicated folder under the temporary directory." }
if (Test-Path -LiteralPath $ResultDir) { throw "Use a new result directory." }

Add-Type @"
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

public static class YouPanStressNative
{
    public struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    public struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X, Y;
        public uint Data, Flags, Time;
        public UIntPtr Extra;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public MouseInput Mouse;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MonitorInfo
    {
        public int Size;
        public Rect Bounds, WorkArea;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }
    public class Sample
    {
        public double AtMs { get; set; }
        public int InputX { get; set; }
        public int ActualX { get; set; }
    }
    public class DragResult
    {
        public long At { get; set; }
        public long Until { get; set; }
        public int Speed { get; set; }
        public int ActualRangePx { get; set; }
        public int ExpectedRangePx { get; set; }
        public int ReleaseErrorPx { get; set; }
        public int PostReleaseDriftPx { get; set; }
        public double FirstMoveMs { get; set; }
        public double PositionErrorP95Px { get; set; }
        public double MoveGapP95Ms { get; set; }
        public double MoveGapMaxMs { get; set; }
        public double SampleGapP95Ms { get; set; }
        public double HeartbeatMaxMs { get; set; }
        public int HeartbeatCount { get; set; }
        public int HeartbeatFailures { get; set; }
        public string HitWindowClass { get; set; }
        public bool ForegroundAtPress { get; set; }
        public Sample[] Samples { get; set; }
    }

    private delegate bool EnumProc(IntPtr hwnd, IntPtr arg);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr arg);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int count);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flag);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int count);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool GetWindowDisplayAffinity(IntPtr hwnd, out uint affinity);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, ref Input input, int size);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flag);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, UIntPtr wParam, IntPtr lParam, uint flags, uint timeout, out UIntPtr result);
    [DllImport("user32.dll")] public static extern uint GetGuiResources(IntPtr process, uint kind);
    [DllImport("winmm.dll")] public static extern uint timeBeginPeriod(uint period);
    [DllImport("winmm.dll")] public static extern uint timeEndPeriod(uint period);
    [DllImport("kernel32.dll")] private static extern ulong GetTickCount64();
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateDC(string driver, string device, string output, IntPtr data);
    [DllImport("gdi32.dll")] private static extern int GetDeviceCaps(IntPtr dc, int index);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr dc, int x, int y);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr destination, int x, int y, int width, int height, IntPtr source, int sourceX, int sourceY, uint mode);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_open_v2(byte[] path, out IntPtr db, int flags, IntPtr vfs);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr callback, IntPtr arg, IntPtr error);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_close(IntPtr db);

    public static long Tick() { return (long)GetTickCount64(); }
    public static IntPtr Find(int pid, string title)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            int owner;
            GetWindowThreadProcessId(hwnd, out owner);
            if (owner != pid || !IsWindowVisible(hwnd)) return true;
            var text = new StringBuilder(256);
            GetWindowText(hwnd, text, text.Capacity);
            if (text.ToString() != title) return true;
            found = hwnd;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    public static MonitorInfo Monitor(IntPtr hwnd)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
        if (!GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref info)) throw new InvalidOperationException("Cannot resolve monitor bounds.");
        return info;
    }

    public static int RefreshHz(string device)
    {
        IntPtr dc = CreateDC("DISPLAY", device, null, IntPtr.Zero);
        if (dc == IntPtr.Zero) return 0;
        try { return GetDeviceCaps(dc, 116); }
        finally { DeleteDC(dc); }
    }

    public static int[] SampleWindowRegion(IntPtr hwnd)
    {
        Rect r;
        if (!GetWindowRect(hwnd, out r)) throw new InvalidOperationException("Cannot resolve screen sample region.");
        var pixels = new int[35];
        IntPtr dc = GetDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) throw new InvalidOperationException("Screen DC is unavailable.");
        IntPtr memory = IntPtr.Zero, bitmap = IntPtr.Zero, previous = IntPtr.Zero;
        try
        {
            int w = r.Right - r.Left, h = r.Bottom - r.Top;
            memory = CreateCompatibleDC(dc);
            bitmap = CreateCompatibleBitmap(dc, w, h);
            if (memory == IntPtr.Zero || bitmap == IntPtr.Zero) throw new InvalidOperationException("Cannot allocate the screen sample.");
            previous = SelectObject(memory, bitmap);
            if (previous == IntPtr.Zero || previous == new IntPtr(-1) || !BitBlt(memory, 0, 0, w, h, dc, r.Left, r.Top, 0x00CC0020))
                throw new InvalidOperationException("Screen pixels cannot be copied.");
            for (int y = 0; y < 5; y++)
                for (int x = 0; x < 7; x++)
                {
                    int px = w * (x + 3) / 12, py = h * (y + 3) / 12;
                    if (GetAncestor(WindowFromPoint(new Point { X = r.Left + px, Y = r.Top + py }), 2) != hwnd)
                        throw new InvalidOperationException("The screen sample area is obstructed.");
                    uint rgb = GetPixel(memory, px, py);
                    if (rgb == UInt32.MaxValue) throw new InvalidOperationException("Screen pixel cannot be sampled.");
                    pixels[y * 7 + x] = (int)rgb;
                }
            return pixels;
        }
        finally
        {
            if (previous != IntPtr.Zero && previous != new IntPtr(-1)) SelectObject(memory, previous);
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            if (memory != IntPtr.Zero) DeleteDC(memory);
            ReleaseDC(IntPtr.Zero, dc);
        }
    }

    public static void SeedEffect(string path, int effect)
    {
        var sql = "CREATE TABLE privacy_meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);"
            + "INSERT INTO privacy_meta VALUES ('effect_selected','" + effect + "');";
        if (effect > 0) sql += "INSERT INTO privacy_meta VALUES ('effect_unlocked_" + effect + "','1');";
        IntPtr db;
        if (sqlite3_open_v2(Encoding.UTF8.GetBytes(path + "\0"), out db, 6, IntPtr.Zero) != 0)
        {
            if (db != IntPtr.Zero) sqlite3_close(db);
            throw new InvalidOperationException("Cannot create isolated test database.");
        }
        try
        {
            if (sqlite3_exec(db, Encoding.UTF8.GetBytes(sql + "\0"), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) != 0)
                throw new InvalidOperationException("Cannot seed isolated effect.");
        }
        finally { sqlite3_close(db); }
    }

    public static bool Heartbeat(IntPtr hwnd, uint timeout, out double ms)
    {
        var sw = Stopwatch.StartNew();
        UIntPtr value;
        bool ok = SendMessageTimeout(hwnd, 0, UIntPtr.Zero, IntPtr.Zero, 2, timeout, out value) != IntPtr.Zero;
        ms = sw.Elapsed.TotalMilliseconds;
        return ok;
    }

    private static void InjectMouse(uint flags, int x = 0, int y = 0)
    {
        var input = new Input { Mouse = new MouseInput { X = x, Y = y, Flags = flags } };
        if (SendInput(1, ref input, Marshal.SizeOf(typeof(Input))) != 1)
            throw new InvalidOperationException("Mouse injection failed. Win32=" + Marshal.GetLastWin32Error());
    }

    private static void MoveMouse(int x, int y)
    {
        int left = GetSystemMetrics(76), top = GetSystemMetrics(77);
        int width = GetSystemMetrics(78), height = GetSystemMetrics(79);
        int absoluteX = (int)((x - left + .5) * 65536 / width);
        int absoluteY = (int)((y - top + .5) * 65536 / height);
        InjectMouse(0xE001, absoluteX, absoluteY); // MOVE | MOVE_NOCOALESCE | VIRTUALDESK | ABSOLUTE
    }

    private static void Press(IntPtr hwnd, int x, int y, int approachMs, DragResult result = null)
    {
        bool swapped = GetSystemMetrics(23) != 0;
        if ((GetAsyncKeyState(swapped ? 2 : 1) & 0x8000) != 0) throw new InvalidOperationException("Primary mouse button is already down.");
        MoveMouse(x, y);
        Thread.Sleep(approachMs);
        var point = new Point { X = x, Y = y };
        IntPtr hit = WindowFromPoint(point);
        if (GetAncestor(hit, 2) != hwnd)
            throw new InvalidOperationException("The QA window is covered or the input point is outside it.");
        if (result != null)
        {
            var name = new StringBuilder(128);
            GetClassName(hit, name, name.Capacity);
            result.HitWindowClass = name.ToString();
            result.ForegroundAtPress = GetForegroundWindow() == hwnd;
        }
        InjectMouse(swapped ? 0x08u : 0x02u);
    }

    private static void Release()
    {
        InjectMouse(GetSystemMetrics(23) != 0 ? 0x10u : 0x04u);
    }

    public static void DoubleClick(IntPtr hwnd, int x, int y)
    {
        for (int i = 0; i < 2; i++)
        {
            Press(hwnd, x, y, 35);
            try { Thread.Sleep(25); }
            finally { Release(); }
            Thread.Sleep(65);
        }
    }

    public static double P95(List<double> values)
    {
        if (values.Count == 0) return -1;
        values.Sort();
        return values[(int)Math.Ceiling(values.Count * .95) - 1];
    }

    public static DragResult Drag(IntPtr hwnd, int x, int y, int direction, int speed, int approachMs)
    {
        Rect start;
        if (!GetWindowRect(hwnd, out start)) throw new InvalidOperationException("Cannot resolve initial window bounds.");
        int amplitude = Math.Max(35, Math.Min(145, speed / 2));
        double legMs = amplitude * 1000.0 / speed;
        var samples = new List<Sample>();
        var result = new DragResult { Speed = speed, At = Tick(), ExpectedRangePx = amplitude };
        using (var done = new ManualResetEvent(false))
        {
            var monitor = new Thread(() =>
            {
                do
                {
                    double ms;
                    if (!Heartbeat(hwnd, 500, out ms)) result.HeartbeatFailures++;
                    result.HeartbeatCount++;
                    result.HeartbeatMaxMs = Math.Max(result.HeartbeatMaxMs, ms);
                } while (!done.WaitOne(45));
            });
            monitor.IsBackground = true;
            Press(hwnd, x, y, approachMs, result);
            bool monitorStarted = false;
            int finalInput = 0;
            try
            {
                monitor.Start();
                monitorStarted = true;
                Thread.Sleep(55);
                var clock = Stopwatch.StartNew();
                int previousInput = 0;
                // Two reversals, then release at a nonzero displacement immediately after the last input.
                while (true)
                {
                    double t = clock.Elapsed.TotalMilliseconds;
                    double leg = t / legMs;
                    double progress = leg <= 1 ? leg : leg <= 2 ? 2 - leg : Math.Min(.75, leg - 2);
                    finalInput = (int)Math.Round(amplitude * progress) * direction;
                    if (finalInput != previousInput)
                    {
                        MoveMouse(x + finalInput, y);
                        previousInput = finalInput;
                    }
                    Rect actual;
                    if (!GetWindowRect(hwnd, out actual)) throw new InvalidOperationException("Window closed during the drag.");
                    samples.Add(new Sample { AtMs = t, InputX = finalInput, ActualX = actual.Left - start.Left });
                    if (leg >= 2.75) break;
                    Thread.Sleep(2);
                }
            }
            finally
            {
                try { Release(); }
                finally
                {
                    done.Set();
                    if (monitorStarted) monitor.Join();
                }
            }

            Thread.Sleep(90);
            Rect settled, later;
            if (!GetWindowRect(hwnd, out settled)) throw new InvalidOperationException("Window closed at release.");
            Thread.Sleep(90);
            if (!GetWindowRect(hwnd, out later)) throw new InvalidOperationException("Window closed after release.");
            result.ReleaseErrorPx = Math.Abs(settled.Left - start.Left - finalInput);
            result.PostReleaseDriftPx = Math.Abs(later.Left - settled.Left);
        }

        var errors = new List<double>();
        var moves = new List<double>();
        var sampling = new List<double>();
        int min = 0, max = 0, previous = 0;
        double lastSampleAt = -1, firstInputAt = -1, lastMoveAt = -1;
        result.FirstMoveMs = -1;
        foreach (Sample sample in samples)
        {
            int input = sample.InputX, actual = sample.ActualX;
            min = Math.Min(min, actual);
            max = Math.Max(max, actual);
            if (firstInputAt < 0 && Math.Abs(input) >= 4) firstInputAt = sample.AtMs;
            if (lastSampleAt >= 0) sampling.Add(sample.AtMs - lastSampleAt);
            lastSampleAt = sample.AtMs;
            if (firstInputAt >= 0) errors.Add(Math.Abs(input - actual));
            if (actual == previous) continue;
            if (result.FirstMoveMs < 0 && firstInputAt >= 0) result.FirstMoveMs = sample.AtMs - firstInputAt;
            if (lastMoveAt >= 0)
            {
                double gap = sample.AtMs - lastMoveAt;
                moves.Add(gap);
                result.MoveGapMaxMs = Math.Max(result.MoveGapMaxMs, gap);
            }
            previous = actual;
            lastMoveAt = sample.AtMs;
        }
        result.ActualRangePx = max - min;
        result.PositionErrorP95Px = P95(errors);
        result.MoveGapP95Ms = P95(moves);
        result.SampleGapP95Ms = P95(sampling);
        result.Samples = samples.ToArray();
        result.Until = Tick();
        return result;
    }
}
"@

function Wait-WidgetWindow($Process, [string]$Title, [int]$TimeoutMs) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($Process.HasExited) { throw "Widget exited unexpectedly (exit code $($Process.ExitCode))." }
        $found = [YouPanStressNative]::Find($Process.Id, $Title)
        if ($found -ne [IntPtr]::Zero) { return $found }
        Start-Sleep -Milliseconds 50
    } while ($clock.ElapsedMilliseconds -lt $TimeoutMs)
    throw "Window did not appear within $TimeoutMs ms: $Title"
}

function Get-Resources($Process) {
    $Process.Refresh()
    [ordered]@{
        PrivateMiB = [Math]::Round($Process.PrivateMemorySize64 / 1MB, 2)
        WorkingSetMiB = [Math]::Round($Process.WorkingSet64 / 1MB, 2)
        Gdi = [YouPanStressNative]::GetGuiResources($Process.Handle, 0)
        User = [YouPanStressNative]::GetGuiResources($Process.Handle, 1)
        Handles = $Process.HandleCount
        Threads = $Process.Threads.Count
        CpuMs = [Math]::Round($Process.TotalProcessorTime.TotalMilliseconds, 2)
    }
}

function Wait-StartupReveal($Process, [string]$LogPath) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($Process.HasExited) { throw "Widget exited during startup (exit code $($Process.ExitCode))." }
        if ((Test-Path -LiteralPath $LogPath) -and (Select-String -LiteralPath $LogPath -Pattern "startup-reveal-done" -Quiet)) { return }
        Start-Sleep -Milliseconds 70
    } while ($clock.ElapsedMilliseconds -lt 8000)
    throw "Startup reveal did not complete within 8 seconds."
}

function Measure-WindowDrags($Window, [string]$Target, $OutputFolder, $Checks) {
    $bounds = ([YouPanStressNative]::Monitor($Window)).WorkArea
    for ($round = 1; $round -le $Repetitions; $round++) {
        foreach ($speed in $Speeds) {
            $rect = New-Object YouPanStressNative+Rect
            if (-not [YouPanStressNative]::GetWindowRect($Window, [ref]$rect)) { throw "Cannot locate $Target." }
            $dpi = [YouPanStressNative]::GetDpiForWindow($Window) / 96.0
            $x = $rect.Left + [int](54 * $dpi)
            $y = $rect.Top + [int]($(if ($Target -eq "Widget") { $WidgetDragY } else { 26 }) * $dpi)
            $direction = if ($rect.Right + 170 -lt $bounds.Right -or $rect.Left - 170 -le $bounds.Left) { 1 } else { -1 }
            $measure = [YouPanStressNative]::Drag($Window, $x, $y, $direction, $speed, $PointerApproachMs)
            $leaf = "{0}-{1}-{2}.csv" -f $Target, $round, $speed
            $measure.Samples | Export-Csv -LiteralPath (Join-Path $OutputFolder $leaf) -Encoding UTF8 -NoTypeInformation
            $record = $measure | Select-Object -Property * -ExcludeProperty Samples
            $valid = $measure.ActualRangePx -ge ($measure.ExpectedRangePx * .55) -and $measure.FirstMoveMs -ge 0
            $Checks.Add([pscustomobject]@{ Window = $Target; Round = $round; Valid = $valid; Metrics = $record })
            Write-Host ("  {0,-8} {1,4}px/s movement={2,3}px first={3,6:N1}ms errorP95={4,6:N1}px release={5,3}px heartbeat={6,6:N1}ms valid={7}" -f
                $Target, $speed, $measure.ActualRangePx, $measure.FirstMoveMs, $measure.PositionErrorP95Px, $measure.ReleaseErrorPx, $measure.HeartbeatMaxMs, $valid)
        }
    }
}

function Invoke-DisplayStorm($Window) {
    $maxMs = 0.0
    $failures = 0
    for ($i = 0; $i -lt 15; $i++) {
        if (-not [YouPanStressNative]::PostMessage($Window, 0x007E, [IntPtr]::Zero, [IntPtr]::Zero) -or
            -not [YouPanStressNative]::PostMessage($Window, 0x031E, [IntPtr]::Zero, [IntPtr]::Zero)) { throw "Posting display messages failed." }
        Start-Sleep -Milliseconds 40
        $ms = 0.0
        if (-not [YouPanStressNative]::Heartbeat($Window, 500, [ref]$ms)) { $failures++ }
        $maxMs = [Math]::Max($maxMs, $ms)
    }
    Start-Sleep -Milliseconds 500
    [ordered]@{ Count = 15; HeartbeatMaxMs = $maxMs; HeartbeatFailures = $failures }
}

function Measure-StationaryRegion($Window) {
    [uint32]$affinity = 0
    if (-not [YouPanStressNative]::GetWindowDisplayAffinity($Window, [ref]$affinity) -or $affinity -ne 0) {
        return [ordered]@{ Sampled = $false; CaptureAffinity = $affinity; Reason = "Capture visibility is unavailable." }
    }
    $darkMax = 0
    $changedFrames = 0
    $previous = $null
    $from = [YouPanStressNative]::Tick()
    for ($i = 0; $i -lt 20; $i++) {
        try { $pixels = [YouPanStressNative]::SampleWindowRegion($Window) }
        catch { return [ordered]@{ Sampled = $false; CaptureAffinity = $affinity; Reason = $_.Exception.Message } }
        $dark = @($pixels | Where-Object { ($_ -band 255) -le 8 -and (($_ -shr 8) -band 255) -le 8 -and (($_ -shr 16) -band 255) -le 8 }).Count
        $darkMax = [Math]::Max($darkMax, $dark)
        if ($previous) {
            $changed = 0
            for ($j = 0; $j -lt $pixels.Count; $j++) {
                foreach ($shift in @(0,8,16)) {
                    if ([Math]::Abs((($pixels[$j] -shr $shift) -band 255) - (($previous[$j] -shr $shift) -band 255)) -ge 8) {
                        $changed++
                        break
                    }
                }
            }
            if ($changed -ge 3) { $changedFrames++ }
        }
        $previous = $pixels
        Start-Sleep -Milliseconds 40
    }
    [ordered]@{ Sampled = $true; From = $from; Until = [YouPanStressNative]::Tick(); CaptureAffinity = $affinity; SamplesPerFrame = 35; Frames = 20; MaxNearBlackPoints = $darkMax; ChangedTransitions = $changedFrames }
}

function Invoke-Scenario([string]$Backend, [int]$EffectId) {
    $folder = Join-Path $ResultDir ("{0}-effect-{1:00}" -f $Backend, $EffectId)
    New-Item -ItemType Directory -Path $folder | Out-Null
    $settings = "<Settings><WelcomeHintDismissed>true</WelcomeHintDismissed><WelcomeHintDismissedVersion>10000</WelcomeHintDismissedVersion><ShowCoinJar>$($CoinJar.IsPresent.ToString().ToLowerInvariant())</ShowCoinJar><X>320</X><Y>280</Y></Settings>"
    [IO.File]::WriteAllText((Join-Path $folder "settings.xml"), $settings, [Text.UTF8Encoding]::new($true))
    [YouPanStressNative]::SeedEffect((Join-Path $folder "privacy.db"), $EffectId)

    $start = [Diagnostics.ProcessStartInfo]::new($ExePath)
    $start.WorkingDirectory = Split-Path -Parent $ExePath
    $start.UseShellExecute = $false
    foreach ($key in @("OFFWORKWIDGET_TEST_WINDOW", "OFFWORKWIDGET_FORCE_WARP", "OFFWORKWIDGET_SCREEN_CAPTURE_TEST", "OFFWORKWIDGET_DISABLE_WGC")) {
        $start.EnvironmentVariables.Remove($key)
    }
    $start.EnvironmentVariables["OFFWORKWIDGET_TEST_DATA"] = $folder
    $start.EnvironmentVariables["OFFWORKWIDGET_GLASS_PROFILE"] = "1"
    $start.EnvironmentVariables["OFFWORKWIDGET_UPDATE_FIRST_DELAY_SECONDS"] = "28800"
    if ($Backend -in "Warp", "WarpNoWgc") { $start.EnvironmentVariables["OFFWORKWIDGET_FORCE_WARP"] = "1" }
    if ($Backend -eq "ForcedScreenCapture") { $start.EnvironmentVariables["OFFWORKWIDGET_SCREEN_CAPTURE_TEST"] = "1" }
    if ($Backend -in "NoWgc", "WarpNoWgc") { $start.EnvironmentVariables["OFFWORKWIDGET_DISABLE_WGC"] = "1" }

    $record = [ordered]@{ Backend = $Backend; Effect = $EffectId; Error = $null; EarlyExit = $false; ForcedCleanup = $false; Drags = [Collections.Generic.List[object]]::new() }
    Write-Host "$Backend effect=$EffectId"
    $process = [Diagnostics.Process]::Start($start)
    try {
        $window = Wait-WidgetWindow $process "有盼" 12000
        Wait-StartupReveal $process (Join-Path $folder "diagnostics\lifecycle.log")
        Start-Sleep -Milliseconds 350
        $monitor = [YouPanStressNative]::Monitor($window)
        $record.Monitor = $monitor.Device
        $record.ReportedHz = [YouPanStressNative]::RefreshHz($monitor.Device)
        $record.Before = Get-Resources $process
        if ($SampleScreen) { $record.StationaryWidgetBefore = Measure-StationaryRegion $window }
        Measure-WindowDrags $window "Widget" $folder $record.Drags
        if ($SampleScreen) { $record.StationaryWidget = Measure-StationaryRegion $window }
        $rect = New-Object YouPanStressNative+Rect
        if (-not [YouPanStressNative]::GetWindowRect($window, [ref]$rect)) { throw "Cannot locate widget before opening settings." }
        $dpi = [YouPanStressNative]::GetDpiForWindow($window) / 96.0
        [YouPanStressNative]::DoubleClick($window, $rect.Left + [int](54 * $dpi), $rect.Top + [int](34 * $dpi))
        $settingsWindow = Wait-WidgetWindow $process "把期待，留在桌角" 6000
        Start-Sleep -Milliseconds 550
        $record.SettingsMonitor = ([YouPanStressNative]::Monitor($settingsWindow)).Device
        $record.SettingsReportedHz = [YouPanStressNative]::RefreshHz($record.SettingsMonitor)
        Measure-WindowDrags $settingsWindow "Settings" $folder $record.Drags
        if ($DisplayMessageStorm) { $record.DisplayMessages = Invoke-DisplayStorm $window }
        if ($SampleScreen) { $record.StationarySettings = Measure-StationaryRegion $settingsWindow }
        $record.After = Get-Resources $process
    } catch {
        $record.Error = $_.Exception.Message
        Write-Warning $record.Error
    } finally {
        $record.EarlyExit = $process.HasExited
        if (-not $record.EarlyExit) {
            try {
                $exitSignal = [Threading.EventWaitHandle]::OpenExisting("Local\OffWorkWidget-InstallerExit-$env:USERNAME-WinUI-Isolated")
                try { [void]$exitSignal.Set() } finally { $exitSignal.Dispose() }
            } catch {
                if (-not $process.HasExited) { Write-Warning $_.Exception.Message }
            }
            if (-not $process.WaitForExit(6500)) {
                $record.ForcedCleanup = $true
                $process.Kill()
                [void]$process.WaitForExit(3000)
            }
        }
        $record.ExitCode = $process.ExitCode
        $process.Dispose()
    }
    $profile = Get-ChildItem -LiteralPath $folder -Filter "glass-profile-*.csv" | Select-Object -First 1
    $record.EffectConfirmed = $false
    if ($profile) {
        $events = @(Import-Csv -LiteralPath $profile.FullName)
        $record.EffectConfirmed = @($events | Where-Object { $_.note -eq "shop-active=$EffectId" }).Count -gt 0
        foreach ($drag in $record.Drags) {
            $pacing = [Collections.Generic.List[double]]::new()
            foreach ($entry in $events) {
                if ($entry.kind -eq "Pacing" -and [long]$entry.at_ms -ge $drag.Metrics.At -and [long]$entry.at_ms -le $drag.Metrics.Until) {
                    $interval = [double]::Parse($entry.ms1, [Globalization.CultureInfo]::InvariantCulture)
                    if ($interval -gt 0) { $pacing.Add($interval) }
                }
            }
            $drag | Add-Member -NotePropertyName CallbackCount -NotePropertyValue $pacing.Count
            $drag | Add-Member -NotePropertyName CallbackIntervalP95Ms -NotePropertyValue ([YouPanStressNative]::P95($pacing))
        }
    }
    $log = Join-Path $folder "diagnostics\lifecycle.log"
    $record.LifecycleAlerts = @()
    if (Test-Path -LiteralPath $log) {
        $record.LifecycleAlerts = @(Select-String -LiteralPath $log -Pattern "glass stalled|unhandled|unobserved-task|begindraw-hr|watchdog force-exit" | ForEach-Object Line)
    }
    $statusPath = Join-Path $folder "capture-status.txt"
    if (Test-Path -LiteralPath $statusPath) { $record.CaptureStatus = (Get-Content -LiteralPath $statusPath -Raw -Encoding UTF8).Trim() }
    $record.InvalidDrags = @($record.Drags | Where-Object { -not $_.Valid }).Count
    $record.ReleaseFailures = @($record.Drags | Where-Object { $_.Valid -and ($_.Metrics.ReleaseErrorPx -gt 1 -or $_.Metrics.PostReleaseDriftPx -gt 1) }).Count
    $record.HeartbeatTimeouts = ($record.Drags | ForEach-Object { $_.Metrics.HeartbeatFailures } | Measure-Object -Sum).Sum
    $record.SlowDrags = @($record.Drags | Where-Object { $_.Metrics.HeartbeatMaxMs -gt $UiHitchThresholdMs }).Count
    $record.Pass = -not ($record.Error -or $record.EarlyExit -or $record.ForcedCleanup -or $record.ExitCode -ne 0 -or
        -not $record.EffectConfirmed -or $record.LifecycleAlerts.Count -gt 0 -or $record.Drags.Count -ne (2 * $Speeds.Count * $Repetitions) -or
        $record.InvalidDrags -gt 0 -or $record.ReleaseFailures -gt 0 -or $record.HeartbeatTimeouts -gt 0 -or $record.SlowDrags -gt 0 -or
        ($record.DisplayMessages -and ($record.DisplayMessages.HeartbeatFailures -gt 0 -or $record.DisplayMessages.HeartbeatMaxMs -gt $UiHitchThresholdMs)))
    $record | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $folder "result.json") -Encoding UTF8
    [pscustomobject]$record
}

$catalog = Join-Path $PSScriptRoot "..\src\OffWorkWidget.Core\EffectCatalog.cs"
$availableEffects = @(Select-String -LiteralPath $catalog -Pattern '^\s+new\((\d+),' | ForEach-Object { [int]$_.Matches[0].Groups[1].Value })
if ($Effects.Count -eq 1 -and $Effects[0] -eq -1) { $Effects = $availableEffects }
if (@($Effects | Where-Object { $_ -notin $availableEffects }).Count -gt 0) { throw "Effects must use catalog IDs or -1 for all catalog entries." }

$backends = switch ($Mode) {
    "All" { "Native"; "Warp"; "ForcedScreenCapture"; "NoWgc"; "WarpNoWgc" }
    "Win11" { "Native" }
    "Win10Fallback" { "ForcedScreenCapture" }
    default { $Mode }
}
foreach ($eventName in @("Activate", "InstallerExit")) {
    $existing = $null
    if ([Threading.EventWaitHandle]::TryOpenExisting("Local\OffWorkWidget-$eventName-$env:USERNAME-WinUI-Isolated", [ref]$existing)) {
        $existing.Dispose()
        throw "An isolated widget is already running for this user."
    }
}

New-Item -ItemType Directory -Path $ResultDir | Out-Null
$os = Get-CimInstance Win32_OperatingSystem
$meta = [ordered]@{
    OS = $os.Caption
    Build = $os.BuildNumber
    Adapters = @(Get-CimInstance Win32_VideoController | Select-Object Name, DriverVersion, CurrentRefreshRate, CurrentHorizontalResolution, CurrentVerticalResolution)
    Binary = $ExePath
    BinarySha256 = (Get-FileHash -LiteralPath (Join-Path (Split-Path -Parent $ExePath) "OffWorkWidget.WinUI.dll")).Hash
    PointerApproachMs = $PointerApproachMs
    WidgetDragYDip = $WidgetDragY
    SpeedsPxPerSecond = $Speeds
    UiHitchThresholdMs = $UiHitchThresholdMs
    Notes = "Native window geometry, WM_NULL response and application render callbacks. Forced modes exercise application paths on this OS. They do not emulate a different OS, physical adapter loss or visible screen presentation."
}
$meta | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $ResultDir "environment.json") -Encoding UTF8
Write-Host "Evidence: $ResultDir"

$previousDpi = [YouPanStressNative]::SetThreadDpiAwarenessContext([IntPtr]::new(-4))
$previousCursor = New-Object YouPanStressNative+Point
$canRestoreCursor = [YouPanStressNative]::GetCursorPos([ref]$previousCursor)
$timerRaised = [YouPanStressNative]::timeBeginPeriod(1) -eq 0
try {
    $runs = @(foreach ($backend in $backends) { foreach ($id in ($Effects | Select-Object -Unique)) { Invoke-Scenario $backend $id } })
    $runs | Select-Object Backend,Effect,Pass,Error,EarlyExit,ForcedCleanup,ExitCode,EffectConfirmed,InvalidDrags,ReleaseFailures,HeartbeatTimeouts,SlowDrags,Monitor,ReportedHz,SettingsMonitor,SettingsReportedHz |
        Export-Csv -LiteralPath (Join-Path $ResultDir "summary.csv") -Encoding UTF8 -NoTypeInformation
    $runs | Select-Object Backend,Effect,Pass,Error,ReportedHz,SettingsReportedHz | Format-Table -AutoSize
    if (@($runs | Where-Object { -not $_.Pass }).Count -gt 0) { exit 1 }
} finally {
    if ($timerRaised) { [void][YouPanStressNative]::timeEndPeriod(1) }
    if ($canRestoreCursor) { [void][YouPanStressNative]::SetCursorPos($previousCursor.X, $previousCursor.Y) }
    if ($previousDpi -ne [IntPtr]::Zero) { [void][YouPanStressNative]::SetThreadDpiAwarenessContext($previousDpi) }
}
exit 0
