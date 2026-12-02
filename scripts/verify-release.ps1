<#
.SYNOPSIS
    Pre-release quality gate verification for YouPan (有盼).
    Validates version consistency across all project/manifest/installer files,
    unit tests, publish payload cleanliness (App.xbf, PRI, zero unused MUI locales),
    and release package integrity (Inno Setup EXE + SHA256, Store MSIX/MSIXUPLOAD).
#>
param(
    [string]$ExpectedVersion = "1.1.85",
    [string]$InstallerOutDir = "D:\Pet\installer-out",
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $RepoRoot
try {
    Write-Host "=== 1. Version Consistency Check ($ExpectedVersion) ===" -ForegroundColor Cyan
    $winuiProj = Get-Content "OffWorkWidget.WinUI.csproj" -Raw
    $coreProj = Get-Content "src\OffWorkWidget.Core\OffWorkWidget.Core.csproj" -Raw
    $manifest = Get-Content "Package.appxmanifest" -Raw
    $iss = Get-Content "installer\OffWorkWidget.iss" -Raw

    if ($winuiProj -notmatch "<Version>$([regex]::Escape($ExpectedVersion))</Version>") { throw "OffWorkWidget.WinUI.csproj Version != $ExpectedVersion" }
    if ($coreProj -notmatch "<Version>$([regex]::Escape($ExpectedVersion))</Version>") { throw "OffWorkWidget.Core.csproj Version != $ExpectedVersion" }
    if ($manifest -notmatch "Version=`"$([regex]::Escape($ExpectedVersion))\.0`"") { throw "Package.appxmanifest Version != $ExpectedVersion.0" }
    if ($iss -notmatch "#define AppVersion `"$([regex]::Escape($ExpectedVersion))`"") { throw "installer\OffWorkWidget.iss AppVersion != $ExpectedVersion" }
    Write-Host "PASS: All 4 version sources match $ExpectedVersion" -ForegroundColor Green

    if (-not $SkipTests) {
        Write-Host "`n=== 2. Automated xUnit Regression Suite ===" -ForegroundColor Cyan
        dotnet test "tests\OffWorkWidget.Tests\OffWorkWidget.Tests.csproj" -c Release --verbosity minimal
        if ($LASTEXITCODE -ne 0) { throw "Unit tests failed" }
    }

    Write-Host "`n=== 3. Publish Payload Integrity & Cleanliness ===" -ForegroundColor Cyan
    $pub = Join-Path $RepoRoot "publish"
    foreach ($req in @("OffWorkWidget.WinUI.exe", "App.xbf", "OffWorkWidget.WinUI.pri", "assets\planets\earth_clouds_2048.jpg", "assets\planets\earth_atmos_2048.jpg", "assets\planets\earth_atmos_4096.jpg")) {
        if (-not (Test-Path (Join-Path $pub $req))) { throw "Missing required publish artifact: $req" }
    }
    $extraMui = Get-ChildItem $pub -Recurse -Filter "*.mui" | Where-Object { $_.Directory.Name -notin @("zh-CN", "zh-TW", "en-US") }
    if ($extraMui.Count -gt 0) { throw "Found $($extraMui.Count) unexpected non-zh/en MUI files in publish\" }
    $staleMedia = Get-ChildItem (Join-Path $pub "assets") -Recurse -Include "*.webm","*.frames.gz","earth_clouds_2048.png","earth_clouds_1024.png"
    if ($staleMedia.Count -gt 0) { throw "Found stale media assets in publish\assets: $($staleMedia.Name -join ', ')" }
    $pubStats = Get-ChildItem $pub -Recurse -File | Measure-Object Length -Sum
    Write-Host ("PASS: publish\ clean ({0:N2} MB across {1} files, 0 extra MUI)" -f ($pubStats.Sum/1MB), $pubStats.Count) -ForegroundColor Green

    Write-Host "`n=== 4. Release Artifacts & SHA256 Verification ===" -ForegroundColor Cyan
    $exe = Join-Path $InstallerOutDir "YouPan-Setup-$ExpectedVersion-x64.exe"
    $shaFile = "$exe.sha256"
    if (-not (Test-Path $exe)) { throw "Missing installer: $exe" }
    if (-not (Test-Path $shaFile)) { throw "Missing SHA256 file: $shaFile" }
    $actualSha = (Get-FileHash $exe -Algorithm SHA256).Hash.ToLowerInvariant()
    $recordedSha = (Get-Content $shaFile -Raw).Trim().Split(' ', [System.StringSplitOptions]::RemoveEmptyEntries)[0].ToLowerInvariant()
    if ($actualSha -ne $recordedSha) { throw "Installer SHA256 mismatch: actual=$actualSha vs file=$recordedSha" }

    $upload = Join-Path $RepoRoot "bin\StorePackages\OffWorkWidget.WinUI_$ExpectedVersion.0_x64.msixupload"
    if (-not (Test-Path $upload)) { throw "Missing Store package: $upload" }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::OpenRead($upload)
    try {
        $hasMsix = $zip.Entries | Where-Object { $_.Name -eq "OffWorkWidget.WinUI_$ExpectedVersion.0_x64.msix" }
        if (-not $hasMsix) { throw "msixupload does not contain OffWorkWidget.WinUI_$ExpectedVersion.0_x64.msix" }
    } finally { $zip.Dispose() }

    Write-Host ("PASS: Installer ({0:N2} MB) SHA256 verified + Store msixupload ({1:N2} MB) verified" -f ((Get-Item $exe).Length/1MB), ((Get-Item $upload).Length/1MB)) -ForegroundColor Green
    Write-Host "`nALL RELEASE GATES PASSED FOR v$ExpectedVersion!" -ForegroundColor Green
} finally {
    Pop-Location
}
