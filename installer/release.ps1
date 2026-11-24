param(
    [Parameter(Mandatory = $true)]
    [string]$Version,
    [string]$OutDir = "D:\Pet\output",
    [string]$InstallerOutDir = "D:\Pet\installer-out",
    [string]$CompilerPath = "C:\Users\17103\Documents\Codex\2026-10-21\b-w\work\installer-release\tools\InnoSetup\ISCC.exe",
    [switch]$NoLaunch,
    [switch]$PublishGitHub,
    [switch]$UploadOnly,
    [string]$Repo = "chguidong/PetTools_Installer_Release",
    [string]$Notes = "",
    [string]$NotesFile = ""
)

$ErrorActionPreference = "Stop"
$src = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$exePath = Join-Path $InstallerOutDir "YouPan-Setup-$Version-x64.exe"
$shaPath = Join-Path $InstallerOutDir "YouPan-Setup-$Version-x64.exe.sha256"

if (-not $UploadOnly) {
    Write-Host "=== [1/4] 清理 obj 与历史废弃素材 ===" -ForegroundColor Cyan
    if (Test-Path "$src\obj") { Remove-Item "$src\obj" -Recurse -Force }
    foreach ($f in @("polar-bear.png", "lihua-office.png", "app-icon.png", "polar-bear-cup-walk.webm")) {
        $p = Join-Path "$OutDir\assets" $f
        if (Test-Path $p) { Remove-Item $p -Force }
    }

    Write-Host "=== [2/4] 复制应用内置 VC++ 运行库 ===" -ForegroundColor Cyan
    $vcDir = Join-Path $src "prerequisites\vc-runtime-x64"
    New-Item -ItemType Directory -Force -Path $vcDir | Out-Null
    foreach ($dll in @("vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll")) {
        Copy-Item "C:\Windows\System32\$dll" -Destination $vcDir -Force
    }

    Write-Host "=== [3/4] 发布自包含 x64 程序 v$Version ===" -ForegroundColor Cyan
    dotnet publish "$src\OffWorkWidget.WinUI.csproj" `
        -c Release -r win-x64 --self-contained true `
        -p:Platform=x64 `
        -p:Version=$Version `
        -p:AssemblyVersion="$Version.0" `
        -p:FileVersion="$Version.0" `
        -p:InformationalVersion=$Version `
        -o $OutDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

    Write-Host "=== [4/4] 构建 Inno Setup 安装包与 SHA-256 ===" -ForegroundColor Cyan
    & (Join-Path $PSScriptRoot "build-installer.ps1") `
        -SkipPublish -PayloadDir $OutDir -OutputDir $InstallerOutDir -CompilerPath $CompilerPath
    if ($LASTEXITCODE -ne 0) { throw "build-installer.ps1 failed with exit code $LASTEXITCODE" }

    Write-Host "`n=== 产物清单 ===" -ForegroundColor Green
    Get-ChildItem "$InstallerOutDir\YouPan-Setup-$Version-x64.*" |
        Select-Object Name, @{N="SizeMB";E={[math]::Round($_.Length/1MB,2)}} |
        Format-Table -AutoSize

    if (-not $NoLaunch) {
        Start-Process "$OutDir\OffWorkWidget.WinUI.exe" -WorkingDirectory $OutDir
    }
}

if ($PublishGitHub) {
    Write-Host "`n=== 发布到 GitHub Release ($Repo / v$Version) ===" -ForegroundColor Cyan
    if (-not (Test-Path $exePath) -or -not (Test-Path $shaPath)) {
        throw "找不到安装包或校验文件：$exePath / $shaPath"
    }
    if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
        throw "未检测到 GitHub CLI (gh)。请先在 PowerShell 运行: winget install GitHub.cli ，再运行 gh auth login 登录。"
    }
    gh auth status *> $null
    if ($LASTEXITCODE -ne 0) {
        throw "GitHub CLI 尚未登录，请先运行: gh auth login（选择 chguidong 账号）。"
    }

    $tag = "v$Version"
    $title = "有盼 $tag"
    $tempNotes = $null
    if (-not [string]::IsNullOrWhiteSpace($NotesFile)) {
        if (-not (Test-Path $NotesFile)) { throw "找不到更新说明文件：$NotesFile" }
        $notesPath = $NotesFile
    } else {
        $body = if ([string]::IsNullOrWhiteSpace($Notes)) { "### 更新内容`n- 日常体验与稳定性优化" } else { $Notes }
        $tempNotes = Join-Path $env:TEMP "youpan-release-notes-$Version.md"
        [System.IO.File]::WriteAllText($tempNotes, $body, (New-Object System.Text.UTF8Encoding($false)))
        $notesPath = $tempNotes
    }

    try {
        gh release view $tag -R $Repo *> $null
        if ($LASTEXITCODE -eq 0) {
            Write-Host "Release $tag 已存在，正在覆盖上传安装包并更新说明..." -ForegroundColor Yellow
            gh release upload $tag $exePath $shaPath --clobber -R $Repo
            if ($LASTEXITCODE -ne 0) { throw "gh release upload failed" }
            gh release edit $tag -R $Repo --title $title --notes-file $notesPath
            if ($LASTEXITCODE -ne 0) { throw "gh release edit failed" }
        } else {
            gh release create $tag $exePath $shaPath -R $Repo --title $title --notes-file $notesPath --latest
            if ($LASTEXITCODE -ne 0) { throw "gh release create failed" }
        }
        Write-Host "`n已成功发布：https://github.com/$Repo/releases/tag/$tag" -ForegroundColor Green
    } finally {
        if ($tempNotes -and (Test-Path $tempNotes)) { Remove-Item $tempNotes -Force -ErrorAction SilentlyContinue }
    }
}
