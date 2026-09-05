<#
.SYNOPSIS
    Build a self-contained, single-architecture distributable of YomiagePlayer.

.DESCRIPTION
    Runs dotnet publish (self-contained, single-file), strips native files
    for architectures other than the target RID (LibVLC and Whisper.net
    ship all Windows/Linux/macOS variants unconditionally), bundles
    ffmpeg (from tools/ffmpeg) and the third-party license notices,
    and drops the result in dist/<Runtime>/YomiagePlayer/. Zips that
    folder (so the archive unpacks to a single "YomiagePlayer" directory)
    unless -SkipZip is passed.

    Output layout (everything the user sees at the top level is either
    the app itself or something they may want to read):

        YomiagePlayer/
          YomiagePlayer.exe           app + .NET runtime + all managed DLLs (single-file bundle)
          THIRD-PARTY-NOTICES.md      license notices (also shown in the Settings window)
          ffmpeg/                     ffmpeg.exe, ffprobe.exe (audio extraction)
          libvlc/<rid>/               LibVLC native libraries + plugins (playback)
          runtimes/                   Whisper.net native libraries (cpu / cuda / vulkan)

    Single-file publish is what keeps the ~300 managed/runtime DLLs out of
    the top level. The remaining .NET native libraries (WPF's
    PresentationNative/wpfgfx etc.) are also packed into the exe and
    extracted to %TEMP%\.net\YomiagePlayer\ on first start
    (IncludeNativeLibrariesForSelfExtract). LibVLC and Whisper.net natives
    stay on disk in their own folders because both libraries locate them
    relative to AppContext.BaseDirectory (the exe folder), which is exactly
    where the app tells them to look.

    NOTE: comments/messages in this script are kept in plain ASCII -
    Windows PowerShell 5.1 misreads BOM-less UTF-8 script files
    containing Japanese text as the system codepage and can corrupt
    parsing (see docs/plans memory notes). Do not add Japanese text
    here without also adding a UTF-8 BOM.

.PARAMETER Runtime
    Target RID. Default win-x64. (win-arm64 is untested.)

.PARAMETER Configuration
    Build configuration. Default Release.

.PARAMETER SkipZip
    Skip creating the zip archive.

.EXAMPLE
    ./scripts/publish.ps1
.EXAMPLE
    ./scripts/publish.ps1 -Runtime win-x64 -SkipZip
#>
param(
    [string]$Runtime = "win-x64",
    [string]$Configuration = "Release",
    [switch]$SkipZip
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
# Staging root for this RID; the folder that ends up in the zip is one level below,
# named without a version so the unpacked directory is always just "YomiagePlayer".
$stageDir = Join-Path $repoRoot "dist\$Runtime"
$outDir = Join-Path $stageDir "YomiagePlayer"
$project = Join-Path $repoRoot "src\YomiagePlayer"

function Stop-RunningOutput {
    # A previous build's exe left running from $stageDir locks its own DLLs,
    # which breaks publish/prune/zip. Only touch processes running from
    # under $stageDir - never anything outside this build's own output.
    if (-not (Test-Path $stageDir)) { return }
    $resolved = (Resolve-Path $stageDir).Path
    Get-Process -Name "YomiagePlayer" -ErrorAction SilentlyContinue | ForEach-Object {
        $procPath = $_.Path
        if ($procPath -and $procPath.StartsWith($resolved, [StringComparison]::OrdinalIgnoreCase)) {
            Write-Host "Stopping running instance from previous build: $procPath (pid $($_.Id))"
            Stop-Process -Id $_.Id -Force
            Start-Sleep -Milliseconds 500
        }
    }
}

Write-Host "== YomiagePlayer publish build ($Runtime / $Configuration) ==" -ForegroundColor Cyan

Stop-RunningOutput

if (Test-Path $stageDir) {
    Write-Host "Removing existing output: $stageDir"
    Remove-Item -Recurse -Force $stageDir
}

# VideoLAN.LibVLC.Windows copies libvlc/{win-x64,win-x86,win-arm64}/ for an
# AnyCPU build regardless of the publish RID. Its targets expose per-arch
# switches, so turn off the ones we are not shipping up front (the prune
# step below still runs as a safety net).
$libvlcProps = switch ($Runtime) {
    "win-x64"   { @("-p:VlcWindowsX86Enabled=false", "-p:VlcWindowsArm64Enabled=false") }
    "win-x86"   { @("-p:VlcWindowsX64Enabled=false", "-p:VlcWindowsArm64Enabled=false") }
    "win-arm64" { @("-p:VlcWindowsX64Enabled=false", "-p:VlcWindowsX86Enabled=false") }
    default     { @() }
}

Write-Host "`n-- dotnet publish --" -ForegroundColor Cyan
# PublishSingleFile: managed assemblies + .NET runtime go inside YomiagePlayer.exe.
# IncludeNativeLibrariesForSelfExtract: the .NET/WPF native DLLs go in too (extracted
#   to %TEMP%\.net\YomiagePlayer\ at first start) so nothing loose is left at the top level.
#   Content files (libvlc/, runtimes/) are NOT affected by this and stay on disk.
# DebugType=embedded: keep line numbers in logged stack traces without shipping .pdb files.
dotnet publish $project `
    -c $Configuration `
    -r $Runtime `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=embedded `
    @libvlcProps `
    -o $outDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed (exit $LASTEXITCODE)" }

Write-Host "`n-- Pruning native files for other architectures --" -ForegroundColor Cyan

# LibVLCSharp unconditionally copies libvlc/{win-x64,win-x86,win-arm64}/
# regardless of the publish RID; keep only the target one (~80-100MB each).
$libvlcDir = Join-Path $outDir "libvlc"
if (Test-Path $libvlcDir) {
    Get-ChildItem $libvlcDir -Directory | Where-Object { $_.Name -ne $Runtime } | ForEach-Object {
        Write-Host "  removing libvlc\$($_.Name)"
        Remove-Item -Recurse -Force $_.FullName
    }
}

# Whisper.net.Runtime.* unconditionally copies runtimes/<rid>/ and
# runtimes/{cuda,vulkan}/<rid>/ for win/linux/macos; keep only the target RID.
$runtimesDir = Join-Path $outDir "runtimes"
if (Test-Path $runtimesDir) {
    Get-ChildItem $runtimesDir -Directory | ForEach-Object {
        if ($_.Name -in @("cuda", "vulkan")) {
            Get-ChildItem $_.FullName -Directory | Where-Object { $_.Name -ne $Runtime } | ForEach-Object {
                Write-Host "  removing runtimes\$($_.Parent.Name)\$($_.Name)"
                Remove-Item -Recurse -Force $_.FullName
            }
        }
        elseif ($_.Name -ne $Runtime) {
            Write-Host "  removing runtimes\$($_.Name)"
            Remove-Item -Recurse -Force $_.FullName
        }
    }
}

Write-Host "`n-- Bundling ffmpeg --" -ForegroundColor Cyan
$ffmpegSrc = Join-Path $repoRoot "tools\ffmpeg"
$ffmpegDst = Join-Path $outDir "ffmpeg"
$ffmpegExe = Join-Path $ffmpegSrc "ffmpeg.exe"
$ffprobeExe = Join-Path $ffmpegSrc "ffprobe.exe"
if ((Test-Path $ffmpegExe) -and (Test-Path $ffprobeExe)) {
    New-Item -ItemType Directory -Force $ffmpegDst | Out-Null
    Copy-Item $ffmpegExe, $ffprobeExe -Destination $ffmpegDst -Force
    Write-Host "  bundled ffmpeg.exe, ffprobe.exe -> ffmpeg\"
}
else {
    Write-Warning "ffmpeg.exe/ffprobe.exe not found under tools/ffmpeg. See tools/ffmpeg/README.md, place them, and re-run."
}

Write-Host "`n-- Bundling license notices --" -ForegroundColor Cyan
$licenseSrc = Join-Path $repoRoot "docs\licenses\THIRD-PARTY-NOTICES.md"
if (Test-Path $licenseSrc) {
    Copy-Item $licenseSrc -Destination $outDir -Force
    Write-Host "  bundled THIRD-PARTY-NOTICES.md"
}

Write-Host "`n-- Top-level layout --" -ForegroundColor Cyan
# The whole point of the single-file publish is a clean top level: the exe,
# the notices, and a few folders. Print it so a CI log shows the result, and
# warn if the publish left loose runtime files (a regression in the
# SDK/package behavior this script relies on) so it gets noticed without
# failing a release over a cosmetic problem.
$topLevel = Get-ChildItem $outDir | Sort-Object { -not $_.PSIsContainer }, Name
foreach ($item in $topLevel) {
    if ($item.PSIsContainer) {
        $count = (Get-ChildItem $item.FullName -Recurse -File | Measure-Object).Count
        Write-Host ("  {0,-28} ({1} files)" -f "$($item.Name)\", $count)
    }
    else {
        Write-Host ("  {0,-28} {1,8:N1} MB" -f $item.Name, ($item.Length / 1MB))
    }
}
$expectedTopLevelFiles = @("YomiagePlayer.exe", "THIRD-PARTY-NOTICES.md")
$unexpected = $topLevel | Where-Object { -not $_.PSIsContainer -and $_.Name -notin $expectedTopLevelFiles }
if ($unexpected) {
    Write-Warning "Unexpected loose files at the top level of the output: $($unexpected.Name -join ', '). Check the publish settings above."
}

$sizeBytes = (Get-ChildItem $outDir -Recurse -File | Measure-Object -Property Length -Sum).Sum
$sizeMb = [math]::Round($sizeBytes / 1MB, 1)
Write-Host "`nOutput size: ${sizeMb}MB ($outDir)" -ForegroundColor Green

if (-not $SkipZip) {
    Write-Host "`n-- Creating zip --" -ForegroundColor Cyan
    Stop-RunningOutput # in case the exe was launched (e.g. for testing) while this script was running
    $zipPath = Join-Path $repoRoot "dist\YomiagePlayer-$Runtime.zip"
    if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
    try {
        # Pass the folder itself (no trailing \*) so the archive unpacks to YomiagePlayer\...
        Compress-Archive -Path $outDir -DestinationPath $zipPath -ErrorAction Stop
        $zipMb = [math]::Round((Get-Item $zipPath).Length / 1MB, 1)
        Write-Host "Created: $zipPath (${zipMb}MB, unpacks to YomiagePlayer\)" -ForegroundColor Green
    }
    catch {
        Write-Warning "Zip creation failed (a file may still be locked by a running process): $($_.Exception.Message)"
        Write-Warning "The unzipped build is still available at: $outDir"
    }
}

Write-Host "`nDone. The Whisper model is not bundled - download it from the Settings window on first run." -ForegroundColor Yellow
