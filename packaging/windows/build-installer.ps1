<#
.SYNOPSIS
    Builds the Lapis Windows installer, Lapis-Setup-<version>-win-x64.exe, with Inno Setup (packaging/windows/Lapis.iss).

.DESCRIPTION
    Publishes the launcher self-contained and single-file for win-x64 (the same publish as
    .github/actions/build-launcher and Scripts/build-lapis.ps1), then compiles Lapis.iss with ISCC.exe and writes
    the installer and its <name>.sha256 (sha256sum format, which Lapis's updater checks) to -Output
    (default artifacts/installer, ignored by git).

    The version is LapisVersion from Lapis.Version.props. With -Release (or -p:LapisRelease=true semantics) it is
    stamped exactly, as release builds are; otherwise it is the dev stamp {LapisVersion}-dev.{LapisMilestone}+{commit}
    the launcher itself reports, written into file names with '.' for '+'. Assemblies keep the LANCommander base
    version from Directory.Build.props (see CLAUDE.md, Versioning).

    Without Inno Setup 6 (ISCC.exe on PATH, in -Iscc or $env:ISCC, or in its usual install folders) the script
    writes a portable zip, Lapis-<version>-win-x64-portable.zip, and its .sha256 instead, with a warning.

.EXAMPLE
    pwsh -ExecutionPolicy Bypass -File packaging/windows/build-installer.ps1

.EXAMPLE
    pwsh -ExecutionPolicy Bypass -File packaging/windows/build-installer.ps1 -Release -PublishDir out/launcher-win-x64
#>
[CmdletBinding()]
param(
    [string] $Output = (Join-Path $PSScriptRoot '..' '..' 'artifacts' 'installer'),
    [string] $Configuration = 'Release',
    # An existing win-x64 publish folder to package; skips dotnet publish
    [string] $PublishDir,
    # Stamp LapisVersion exactly (a release build), not the dev version
    [switch] $Release,
    # Overrides the version (SemVer) written into the installer and its file name
    [string] $Version,
    # Path to ISCC.exe
    [string] $Iscc = $env:ISCC
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
$Output = [IO.Path]::GetFullPath($Output)

function Get-PropsValue([string] $file, [string] $name) {
    $match = Select-String -Path (Join-Path $root $file) -Pattern "<$name>([^<]+)</$name>" | Select-Object -First 1
    if (-not $match) { throw "No <$name> in $file" }
    $match.Matches[0].Groups[1].Value
}

function Invoke-Native([string] $what, [scriptblock] $command) {
    Write-Host "==> $what" -ForegroundColor Cyan
    & $command
    if ($LASTEXITCODE -ne 0) { throw "$what failed (exit code $LASTEXITCODE)" }
}

function Write-Sha256([string] $file) {
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $file).Hash.ToLowerInvariant()
    $name = Split-Path -Leaf $file
    Set-Content -LiteralPath "$file.sha256" -Value "$hash  $name" -Encoding ascii -NoNewline
    Write-Host "    $file"
    Write-Host "    $file.sha256 ($hash)"
}

function Find-Iscc {
    if ($Iscc) {
        if (Test-Path -LiteralPath $Iscc) { return (Resolve-Path -LiteralPath $Iscc).Path }
        throw "ISCC.exe not found at $Iscc"
    }

    $onPath = Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue
    if ($onPath) { return $onPath.Source }

    $candidates = @(
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
    )
    $candidates | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
}

# --- Version ----------------------------------------------------------------------------------

$base = Get-PropsValue 'Directory.Build.props' 'Version'
$lapis = Get-PropsValue 'Lapis.Version.props' 'LapisVersion'
$milestone = Get-PropsValue 'Lapis.Version.props' 'LapisMilestone'

if (-not $Version) {
    if ($Release) {
        $Version = $lapis
    }
    else {
        $commit = if ($env:GITHUB_SHA) { $env:GITHUB_SHA } else { (git -C $root rev-parse --short=8 HEAD 2>$null) }
        if (-not $commit -or $commit -notmatch '^[0-9A-Za-z]+$') { $commit = 'local' }
        $commit = $commit.Substring(0, [Math]::Min(8, $commit.Length))
        $Version = "$lapis-dev.$milestone+$commit"
    }
}

if ($Version -notmatch '^(\d+)\.(\d+)\.(\d+)') { throw "Version '$Version' isn't SemVer" }
$numericVersion = "$($Matches[1]).$($Matches[2]).$($Matches[3]).0"
$fileVersion = $Version -replace '\+', '.'

Write-Host "Lapis v$Version (based on LANCommander v$base) -> $Output" -ForegroundColor Green
New-Item -ItemType Directory -Force -Path $Output | Out-Null

# --- Publish ----------------------------------------------------------------------------------

if (-not $PublishDir) {
    $PublishDir = Join-Path $Output 'publish-win-x64'
    Remove-Item -Recurse -Force $PublishDir -ErrorAction SilentlyContinue

    $baseNumeric = ($base -split '-')[0] + '.0'
    $publishArgs = @(
        (Join-Path $root 'Lapis.Launcher' 'Lapis.Launcher.csproj'), '-c', $Configuration,
        # Self-contained single-file win-x64 (win-x64.pubxml); --runtime as well, so restore uses it too
        '--runtime', 'win-x64', "-p:PublishProfileFullPath=$(Join-Path $PSScriptRoot 'win-x64.pubxml')",
        "-p:Version=$base", "-p:AssemblyVersion=$baseNumeric", "-p:FileVersion=$baseNumeric", "-p:InformationalVersion=$base",
        '-o', $PublishDir
    )
    if ($Release) { $publishArgs += '-p:LapisRelease=true' }

    # The x86 packaging worker is Native AOT and needs the MSVC build tools (vswhere on PATH); without them,
    # fall back to a self-contained worker, like Scripts/build-lapis.ps1
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer'
    if ((Test-Path $vswhere) -and -not ($env:PATH -split ';' -contains $vswhere)) { $env:PATH = "$env:PATH;$vswhere" }

    Write-Host '==> Publish launcher (win-x64)' -ForegroundColor Cyan
    dotnet publish @publishArgs
    if ($LASTEXITCODE -ne 0) {
        Write-Warning 'Publishing with the Native AOT packaging worker failed (MSVC build tools missing?); retrying with a self-contained worker (-p:PackagingWorkerAot=false).'
        Invoke-Native 'Publish launcher (win-x64, self-contained worker)' { dotnet publish @publishArgs -p:PackagingWorkerAot=false }
    }
}

$PublishDir = (Resolve-Path $PublishDir).Path
if (-not (Test-Path (Join-Path $PublishDir 'Lapis.Launcher.exe'))) { throw "No Lapis.Launcher.exe in $PublishDir" }
Get-ChildItem -LiteralPath $PublishDir -Recurse -Filter '*.pdb' | Remove-Item -Force

# The pinned lapis-p2p sidecar goes in the install beside the other bundled binaries (skipped when already there)
& (Join-Path $root 'Scripts' 'fetch-lapis-p2p.ps1') -Runtime win-x64 -PublishDir $PublishDir

# --- Installer, or a portable zip ----------------------------------------------------------------

$compiler = Find-Iscc

if ($compiler) {
    $name = "Lapis-Setup-$fileVersion-win-x64"
    Invoke-Native "Compile installer ($compiler)" {
        & $compiler /Qp "/DAppVersion=$Version" "/DNumericVersion=$numericVersion" "/DSourceDir=$PublishDir" `
            "/DOutputDir=$Output" "/DOutputName=$name" (Join-Path $PSScriptRoot 'Lapis.iss')
    }
    Write-Sha256 (Join-Path $Output "$name.exe")
}
else {
    Write-Warning 'Inno Setup 6 (ISCC.exe) was not found: writing a portable zip instead of the installer. Install it (winget install JRSoftware.InnoSetup) or pass -Iscc.'
    $zip = Join-Path $Output "Lapis-$fileVersion-win-x64-portable.zip"
    Remove-Item -Force $zip -ErrorAction SilentlyContinue
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($PublishDir, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
    Write-Sha256 $zip
}

Write-Host "Done: Lapis v$Version" -ForegroundColor Green
