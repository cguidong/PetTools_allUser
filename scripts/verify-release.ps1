<#
.SYNOPSIS
    Pre-release quality gate verification for YouPan (有盼).
    Validates version consistency across all project/manifest/installer files,
    unit tests, publish payload cleanliness (App.xbf, PRI, zero unused MUI locales),
    and release package integrity (Inno Setup EXE + SHA256, Store MSIX/MSIXUPLOAD).
#>
param(
    [string]$ExpectedVersion = "1.1.86",
    [string]$InstallerOutDir = "D:\Pet\installer-out",
    [string]$PublishDir = "$PSScriptRoot\..\publish",
    [string]$StoreOutDir = "$PSScriptRoot\..\bin\StorePackages",
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $RepoRoot
try {
    Write-Host "=== 1. Version Consistency Check ($ExpectedVersion) ===" -ForegroundColor Cyan
    $winuiProj = Get-Content -LiteralPath "OffWorkWidget.WinUI.csproj" -Raw -Encoding UTF8
    $coreProj = Get-Content -LiteralPath "src\OffWorkWidget.Core\OffWorkWidget.Core.csproj" -Raw -Encoding UTF8
    $manifest = Get-Content -LiteralPath "Package.appxmanifest" -Raw -Encoding UTF8
    $iss = Get-Content -LiteralPath "installer\OffWorkWidget.iss" -Raw -Encoding UTF8

    if ($winuiProj -notmatch "<Version>$([regex]::Escape($ExpectedVersion))</Version>") { throw "OffWorkWidget.WinUI.csproj Version != $ExpectedVersion" }
    foreach ($field in @("AssemblyVersion", "FileVersion")) {
        if ($winuiProj -notmatch "<$field>$([regex]::Escape($ExpectedVersion))\.0</$field>") { throw "OffWorkWidget.WinUI.csproj $field != $ExpectedVersion.0" }
    }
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
    $pub = (Resolve-Path -LiteralPath $PublishDir).Path
    $planetFiles = @("earth_atmos_2048.jpg", "earth_atmos_4096.jpg", "earth_clouds_2048.jpg", "earth_lights_2048.png", "earth_specular_2048.jpg", "moon_1024.jpg")
    $unlockFlag = Get-Content -LiteralPath "Storage\PrivacyStore.KoiColony.cs" -Raw -Encoding UTF8
    if ($unlockFlag -notmatch '(?m)^\s*internal static readonly bool Koi3DAdminUnlockAllRare\s*=\s*false\s*;') { throw "Koi3DAdminUnlockAllRare must be false." }
    foreach ($planet in $planetFiles) {
        if (-not (Test-Path -LiteralPath "assets\planets\$planet" -PathType Leaf)) { throw "Missing required source texture: $planet" }
    }
    $requiredPublish = @("OffWorkWidget.WinUI.exe", "OffWorkWidget.WinUI.dll", "App.xbf", "OffWorkWidget.WinUI.pri")
    $requiredPublish += @($planetFiles | ForEach-Object { "assets\planets\$_" })
    foreach ($req in $requiredPublish) {
        $file = Get-Item -LiteralPath (Join-Path $pub $req) -ErrorAction SilentlyContinue
        if (-not $file -or $file.PSIsContainer -or $file.Length -eq 0) { throw "Missing or empty required publish artifact: $req" }
    }
    if ((Get-Item -LiteralPath (Join-Path $pub "OffWorkWidget.WinUI.dll")).VersionInfo.FileVersion -ne "$ExpectedVersion.0") {
        throw "Published application file version != $ExpectedVersion.0"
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
    $installerVersion = (Get-Item -LiteralPath $exe).VersionInfo
    $installerFixedVersion = "{0}.{1}.{2}.{3}" -f $installerVersion.FileMajorPart, $installerVersion.FileMinorPart,
        $installerVersion.FileBuildPart, $installerVersion.FilePrivatePart
    if ($installerFixedVersion -ne "$ExpectedVersion.0") { throw "Installer file version != $ExpectedVersion.0" }
    $actualSha = (Get-FileHash $exe -Algorithm SHA256).Hash.ToLowerInvariant()
    $recordedSha = (Get-Content $shaFile -Raw).Trim().Split(' ', [System.StringSplitOptions]::RemoveEmptyEntries)[0].ToLowerInvariant()
    if ($actualSha -ne $recordedSha) { throw "Installer SHA256 mismatch: actual=$actualSha vs file=$recordedSha" }

    $upload = Join-Path $StoreOutDir "OffWorkWidget.WinUI_$ExpectedVersion.0_x64.msixupload"
    if (-not (Test-Path $upload)) { throw "Missing Store package: $upload" }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::OpenRead($upload)
    try {
        $msixName = "OffWorkWidget.WinUI_$ExpectedVersion.0_x64.msix"
        $entry = $zip.GetEntry($msixName)
        if (-not $entry) { throw "msixupload does not contain $msixName" }
        $packageStream = $entry.Open()
        try {
            $package = [System.IO.Compression.ZipArchive]::new($packageStream, [System.IO.Compression.ZipArchiveMode]::Read, $true)
            try {
                $requiredStore = @("AppxManifest.xml", "AppxBlockMap.xml", "resources.pri", "OffWorkWidget.WinUI.exe", "OffWorkWidget.WinUI.dll")
                $requiredStore += @($planetFiles | ForEach-Object { "assets/planets/$_" })
                foreach ($name in $requiredStore) {
                    $packageEntry = $package.GetEntry($name.Replace('\', '/'))
                    if (-not $packageEntry -or $packageEntry.Length -eq 0) { throw "Missing or empty Store package entry: $name" }
                }
                $reader = [IO.StreamReader]::new($package.GetEntry("AppxManifest.xml").Open())
                try { [xml]$storeManifest = $reader.ReadToEnd() } finally { $reader.Dispose() }
                [xml]$sourceManifest = $manifest
                $identity = $storeManifest.Package.Identity
                if ($identity.Version -ne "$ExpectedVersion.0" -or $identity.ProcessorArchitecture -ne "x64" -or
                    $identity.Name -ne $sourceManifest.Package.Identity.Name -or $identity.Publisher -ne $sourceManifest.Package.Identity.Publisher) {
                    throw "Store package manifest identity, version or architecture does not match."
                }
            } finally { $package.Dispose() }
        } finally { $packageStream.Dispose() }
    } finally { $zip.Dispose() }

    Write-Host ("PASS: Installer ({0:N2} MB) SHA256 verified + Store msixupload ({1:N2} MB) verified" -f ((Get-Item $exe).Length/1MB), ((Get-Item $upload).Length/1MB)) -ForegroundColor Green
    Write-Host "`nSTATIC PACKAGE CHECKS PASSED FOR v$ExpectedVersion. Run the interactive stress checks separately." -ForegroundColor Green
} finally {
    Pop-Location
}
