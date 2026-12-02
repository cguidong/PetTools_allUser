param(
    [ValidateSet("All", "Win11", "Win10Fallback")]
    [string]$Mode = "All",
    [string]$ExePath = "$PSScriptRoot\..\publish\OffWorkWidget.WinUI.exe"
)

$ErrorActionPreference = "Stop"
$ExePath = (Resolve-Path $ExePath).Path

Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class StressWin32 {
    public struct RECT { public int Left, Top, Right, Bottom; }
    public struct POINT { public int X, Y; }
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int X, int Y);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT pt);
    [DllImport("user32.dll")] public static extern void mouse_event(uint dwFlags, int dx, int dy, uint dwData, UIntPtr dwExtraInfo);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, UIntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out UIntPtr lpdwResult);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);
    public static IntPtr FindMainWindow(int targetPid) {
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, _) => {
            if (!IsWindowVisible(h)) return true;
            uint pid; RECT r; GetWindowThreadProcessId(h, out pid);
            if (pid == (uint)targetPid && GetWindowRect(h, out r) && (r.Right - r.Left) > 120 && (r.Bottom - r.Top) > 80) {
                found = h;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }
    public static bool CheckResponsive(IntPtr hwnd, uint timeoutMs, out double ms) {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        UIntPtr res;
        IntPtr ok = SendMessageTimeout(hwnd, 0x0000 /* WM_NULL */, UIntPtr.Zero, IntPtr.Zero, 0x0002 /* SMTO_ABORTIFHUNG */, timeoutMs, out res);
        sw.Stop();
        ms = sw.Elapsed.TotalMilliseconds;
        return ok != IntPtr.Zero;
    }
}
"@

function Stop-IsolatedWidget {
    try {
        $ev = [System.Threading.EventWaitHandle]::OpenExisting("Local\OffWorkWidget-InstallerExit-$env:USERNAME-WinUI-Isolated")
        $ev.Set() | Out-Null
        $ev.Dispose()
    } catch { }
}

function Invoke-SmoothDrag([IntPtr]$hwnd, [int]$dxTotal, [int]$dyTotal, [double]$speedPxPerSec) {
    $rect = New-Object StressWin32+RECT
    if (-not [StressWin32]::GetWindowRect($hwnd, [ref]$rect)) { return @{ MaxUiMs = -1; Hung = $true } }
    $sx = [int](($rect.Left + $rect.Right) / 2)
    $sy = [int]($rect.Top + 36)
    $dist = [Math]::Sqrt($dxTotal * $dxTotal + $dyTotal * $dyTotal)
    $durationSec = [Math]::Max(0.18, $dist / [Math]::Max(30.0, $speedPxPerSec))
    $steps = [Math]::Max(12, [int]($durationSec * 90))
    $stepMs = [int][Math]::Max(4, ($durationSec * 1000.0) / $steps)

    [StressWin32]::SetCursorPos($sx, $sy) | Out-Null
    Start-Sleep -Milliseconds 30
    [StressWin32]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero) # LEFTDOWN
    $maxMs = 0.0
    $hung = $false
    try {
        for ($i = 1; $i -le $steps; $i++) {
            $t = $i / [double]$steps
            $nx = $sx + [int]($dxTotal * $t)
            $ny = $sy + [int]($dyTotal * $t)
            [StressWin32]::SetCursorPos($nx, $ny) | Out-Null
            if ($i % 10 -eq 0) {
                $respMs = 0.0
                if (-not [StressWin32]::CheckResponsive($hwnd, 1500, [ref]$respMs)) { $hung = $true }
                if ($respMs -gt $maxMs) { $maxMs = $respMs }
            }
            Start-Sleep -Milliseconds $stepMs
        }
    } finally {
        [StressWin32]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero) # LEFTUP
    }
    return @{ MaxUiMs = [Math]::Round($maxMs, 2); Hung = $hung }
}

function Run-Scenario([string]$runMode) {
    Write-Host "`n============================================================" -ForegroundColor Cyan
    Write-Host "  YouPan Isolated Full Stress Verify — Mode: $runMode" -ForegroundColor Cyan
    Write-Host "============================================================" -ForegroundColor Cyan

    $tmp = Join-Path $env:TEMP ("youpan_stress_" + $runMode + "_" + (Get-Date -Format "HHmmss"))
    New-Item -ItemType Directory -Force -Path $tmp | Out-Null
    '<?xml version="1.0" encoding="utf-8"?><Settings><WelcomeHintDismissed>true</WelcomeHintDismissed></Settings>' | Set-Content (Join-Path $tmp "settings.xml") -Encoding UTF8

    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $ExePath
    $psi.UseShellExecute = $false
    $psi.EnvironmentVariables["OFFWORKWIDGET_TEST_DATA"] = $tmp
    if ($runMode -eq "Win10Fallback") {
        $psi.EnvironmentVariables["OFFWORKWIDGET_SCREEN_CAPTURE_TEST"] = "1"
    }

    $proc = [System.Diagnostics.Process]::Start($psi)
    try {
        # Wait up to 12s for main window
        $hwnd = [IntPtr]::Zero
        for ($w = 0; $w -lt 60; $w++) {
            if ($proc.HasExited) { throw "Process crashed on startup (exit=$($proc.ExitCode))" }
            $hwnd = [StressWin32]::FindMainWindow($proc.Id)
            if ($hwnd -ne [IntPtr]::Zero) { break }
            Start-Sleep -Milliseconds 200
        }
        if ($hwnd -eq [IntPtr]::Zero) { throw "Main window did not appear within 12s" }
        Start-Sleep -Milliseconds 1500

        $baseMem = [Math]::Round($proc.PrivateMemorySize64 / 1MB, 1)
        $baseGdi = [StressWin32]::GetGuiResources($proc.Handle, 0)
        $baseUsr = [StressWin32]::GetGuiResources($proc.Handle, 1)
        Write-Host ("Baseline: Private={0} MB, GDI={1}, USER={2}, Handles={3}" -f $baseMem, $baseGdi, $baseUsr, $proc.HandleCount)

        # 1. Five-speed drag test (Slowest -> Ultra-fast)
        $speeds = @(
            @{ Name = "缓慢 (60 px/s)";   Speed = 60;   Dx = 120;  Dy = 40 },
            @{ Name = "慢速 (200 px/s)";  Speed = 200;  Dx = -180; Dy = 80 },
            @{ Name = "中速 (600 px/s)";  Speed = 600;  Dx = 320;  Dy = -120 },
            @{ Name = "快速 (1400 px/s)"; Speed = 1400; Dx = -420; Dy = 180 },
            @{ Name = "超快 (3000 px/s)"; Speed = 3000; Dx = 520;  Dy = -200 }
        )
        $anyFail = $false
        foreach ($s in $speeds) {
            $res = Invoke-SmoothDrag -hwnd $hwnd -dxTotal $s.Dx -dyTotal $s.Dy -speedPxPerSec $s.Speed
            $status = if ($res.Hung -or $proc.HasExited) { $anyFail = $true; "FAIL (HUNG/CRASH)" } else { "PASS" }
            Write-Host ("  Drag {0,-18} -> MaxUI={1,6} ms  [{2}]" -f $s.Name, $res.MaxUiMs, $status)
            Start-Sleep -Milliseconds 250
        }

        # 2. Simulated eGPU / DWM Reset Storm (15x WM_DISPLAYCHANGE + WM_DWMCOMPOSITIONCHANGED)
        Write-Host "  Running 15x Display/DWM Reset Storm..."
        $stormMaxMs = 0.0
        $stormHung = $false
        for ($k = 0; $k -lt 15; $k++) {
            [StressWin32]::PostMessage($hwnd, 0x007E, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
            [StressWin32]::PostMessage($hwnd, 0x031E, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
            Start-Sleep -Milliseconds 40
            $rm = 0.0
            if (-not [StressWin32]::CheckResponsive($hwnd, 1500, [ref]$rm)) { $stormHung = $true }
            if ($rm -gt $stormMaxMs) { $stormMaxMs = $rm }
        }
        Start-Sleep -Milliseconds 900
        $stormStatus = if ($stormHung -or $proc.HasExited) { $anyFail = $true; "FAIL" } else { "PASS" }
        Write-Host ("  Display/DWM Storm (15x) -> MaxUI={0,6} ms  [{1}]" -f ([Math]::Round($stormMaxMs, 2)), $stormStatus)

        # 3. Check final resource delta + lifecycle.log anomalies
        $proc.Refresh()
        $endMem = [Math]::Round($proc.PrivateMemorySize64 / 1MB, 1)
        $endGdi = [StressWin32]::GetGuiResources($proc.Handle, 0)
        $endUsr = [StressWin32]::GetGuiResources($proc.Handle, 1)
        Write-Host ("Final:    Private={0} MB (delta {1:+0.0;-0.0}), GDI={2} (delta {3:+0;-0}), USER={4} (delta {5:+0;-0})" -f `
            $endMem, ($endMem - $baseMem), $endGdi, ($endGdi - $baseGdi), $endUsr, ($endUsr - $baseUsr))

        Stop-IsolatedWidget
        if (-not $proc.WaitForExit(5000)) {
            $anyFail = $true
            Write-Host "  WARN: Graceful exit timed out (5s), forcing stop on isolated PID $($proc.Id)" -ForegroundColor Yellow
            $proc.Kill()
        }

        $logPath = Join-Path $tmp "diagnostics\lifecycle.log"
        $statusPath = Join-Path $tmp "capture-status.txt"
        if (Test-Path $statusPath) { Write-Host ("  capture-status: " + (Get-Content $statusPath -Raw).Trim()) }
        if (Test-Path $logPath) {
            $lines = Get-Content $logPath
            $cropCount = ($lines | Where-Object { $_ -match "reason=crop:" }).Count
            $stallCount = ($lines | Where-Object { $_ -match "glass stalled|unhandled|unobserved-task|begindraw-hr|degraded=" }).Count
            Write-Host ("  lifecycle.log: total={0}, cropEvents={1}, errorsOrStalls={2}" -f $lines.Count, $cropCount, $stallCount)
            if ($stallCount -gt 0) { $anyFail = $true }
        }

        if ($anyFail) { Write-Host "RESULT [$runMode]: ATTENTION NEEDED" -ForegroundColor Red }
        else { Write-Host "RESULT [$runMode]: ALL PASS (0 crashes, 0 hangs, 0 stalls)" -ForegroundColor Green }
    } finally {
        if (-not $proc.HasExited) {
            Stop-IsolatedWidget
            if (-not $proc.WaitForExit(3000)) { try { $proc.Kill() } catch { } }
        }
    }
}

if ($Mode -eq "All" -or $Mode -eq "Win11") { Run-Scenario "Win11" }
if ($Mode -eq "All" -or $Mode -eq "Win10Fallback") { Run-Scenario "Win10Fallback" }
