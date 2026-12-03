param(
    [ValidateSet("Auto", "Light", "Dark")]
    [string]$Mode = "Auto",
    [switch]$ForceWarp,
    [switch]$DisableWgc,
    [switch]$StayOpen,
    [int]$Seconds = 20
)

$ErrorActionPreference = "Stop"
$ProjectRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not $ProjectRoot) { $ProjectRoot = $PWD.Path }

$ExePath = Join-Path $ProjectRoot "publish\OffWorkWidget.WinUI.exe"
if (-not (Test-Path $ExePath)) {
    Write-Host "未找到 .\publish\OffWorkWidget.WinUI.exe，正在先执行 Release 构建..." -ForegroundColor Yellow
    dotnet publish (Join-Path $ProjectRoot "OffWorkWidget.WinUI.csproj") -c Release -p:Platform=x64 -r win-x64 --self-contained true -o (Join-Path $ProjectRoot "publish")
    if ($LASTEXITCODE -ne 0) { throw "编译失败。" }
}

$TestDataDir = Join-Path $env:TEMP ("OffWorkWidget-TransparentTest-" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory -Force $TestDataDir | Out-Null

$prevWarp = $env:OFFWORKWIDGET_FORCE_WARP
$prevWgc  = $env:OFFWORKWIDGET_DISABLE_WGC
$prevData = $env:OFFWORKWIDGET_TEST_DATA

try {
    $env:OFFWORKWIDGET_TEST_DATA = $TestDataDir
    if ($ForceWarp) { $env:OFFWORKWIDGET_FORCE_WARP = "1" } else { Remove-Item Env:OFFWORKWIDGET_FORCE_WARP -ErrorAction SilentlyContinue }
    if ($DisableWgc) { $env:OFFWORKWIDGET_DISABLE_WGC = "1" } else { Remove-Item Env:OFFWORKWIDGET_DISABLE_WGC -ErrorAction SilentlyContinue }

    $argsList = @()
    if (-not $StayOpen) { $argsList += "--smoke-test" }
    switch ($Mode) {
        "Light" { $argsList += "--smoke-light" }
        "Dark"  { $argsList += "--smoke-dark" }
    }

    $warpVal = if ($env:OFFWORKWIDGET_FORCE_WARP) { $env:OFFWORKWIDGET_FORCE_WARP } else { "0" }
    $wgcVal  = if ($env:OFFWORKWIDGET_DISABLE_WGC) { $env:OFFWORKWIDGET_DISABLE_WGC } else { "0" }
    Write-Host "启动测试进程: $ExePath" -ForegroundColor Cyan
    Write-Host "  外观模式 : $Mode | OFFWORKWIDGET_FORCE_WARP=$warpVal | OFFWORKWIDGET_DISABLE_WGC=$wgcVal"
    Write-Host "  隔离目录 : $TestDataDir"

    $proc = Start-Process -FilePath $ExePath -ArgumentList $argsList -PassThru

    if ($StayOpen) {
        Write-Host "已保持运行（-StayOpen）。你可以把小组件拖到浏览器/代码窗/暗亮背景上观察 100% 透明效果；按 Enter 结束测试并清理临时目录..." -ForegroundColor Green
        [void][System.Console]::ReadLine()
        if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue }
    } else {
        $null = $proc.WaitForExit($Seconds * 1000)
        if (-not $proc.HasExited) {
            Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
        }
    }

    $runtimeLog = Join-Path $TestDataDir "runtime.txt"
    $previewLog = Join-Path $TestDataDir "preview-source.txt"
    if (Test-Path $runtimeLog) { Write-Host "`n--- runtime.txt ---"; Get-Content $runtimeLog }
    if (Test-Path $previewLog) { Write-Host "`n--- preview-source.txt ---"; Get-Content $previewLog }
}
finally {
    if ($null -ne $prevWarp) { $env:OFFWORKWIDGET_FORCE_WARP = $prevWarp } else { Remove-Item Env:OFFWORKWIDGET_FORCE_WARP -ErrorAction SilentlyContinue }
    if ($null -ne $prevWgc)  { $env:OFFWORKWIDGET_DISABLE_WGC = $prevWgc }   else { Remove-Item Env:OFFWORKWIDGET_DISABLE_WGC -ErrorAction SilentlyContinue }
    if ($null -ne $prevData) { $env:OFFWORKWIDGET_TEST_DATA = $prevData } else { Remove-Item Env:OFFWORKWIDGET_TEST_DATA -ErrorAction SilentlyContinue }

    Start-Sleep -Milliseconds 300
    if (Test-Path $TestDataDir) {
        Remove-Item $TestDataDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
