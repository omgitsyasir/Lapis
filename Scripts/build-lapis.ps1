<#
.SYNOPSIS
    Builds Lapis locally: the linux/amd64 server Docker image and the self-contained win-x64 and
    linux-x64 launcher archives, matching .github/workflows/release.yml.

.DESCRIPTION
    Everything is written under -Output (default artifacts/lapis, ignored by git):
      Lapis-win-x64-v<LapisVersion>.zip, Lapis-linux-x64-v<LapisVersion>.tar.gz, and the Docker build
      context in docker/.
    The image is tagged <ImageName>:v<LapisVersion> and <ImageName>:latest.

    Assemblies get the LANCommander base version from Directory.Build.props, not the Lapis version
    (see Lapis.Version.props), exactly as the release workflow builds them.

    Needs the .NET 10 SDK, npm ci run once in Lapis.Server and Lapis.Server.UI,
    and Docker for the image. The win-x64 launcher's x86 packaging worker is Native AOT and needs
    the MSVC build tools; without them the script falls back to a self-contained worker, with a
    warning. Unlike the release workflow, the local linux-x64 archive does not bundle libvlc.

.EXAMPLE
    pwsh Scripts/build-lapis.ps1

.EXAMPLE
    pwsh Scripts/build-lapis.ps1 -SkipDocker
#>
[CmdletBinding()]
param(
    [string] $Output = (Join-Path $PSScriptRoot '..' 'artifacts' 'lapis'),
    [string] $ImageName = 'ghcr.io/omgitsyasir/lapis-server',
    [string] $Configuration = 'Release',
    [switch] $SkipDocker,
    [switch] $SkipLauncher
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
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

$base = Get-PropsValue 'Directory.Build.props' 'Version'
$lapis = Get-PropsValue 'Lapis.Version.props' 'LapisVersion'
$numeric = ($base -split '-')[0] + '.0'

$versionArgs = @(
    "-p:Version=$base", "-p:AssemblyVersion=$numeric", "-p:FileVersion=$numeric", "-p:InformationalVersion=$base"
)

Write-Host "Lapis v$lapis (based on LANCommander v$base) -> $Output" -ForegroundColor Green
New-Item -ItemType Directory -Force -Path $Output | Out-Null

# --- Server image -----------------------------------------------------------------------------

if (-not $SkipDocker) {
    if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
        throw 'Docker was not found. Install it, or pass -SkipDocker to build only the launcher archives.'
    }

    foreach ($project in 'Lapis.Server', 'Lapis.Server.UI') {
        if (-not (Test-Path (Join-Path $root $project 'node_modules'))) {
            throw "Run 'npm ci' in $project first; the server build packages its front end."
        }
    }

    # A context of its own, so the repo's Lapis.Server folder is never touched
    $context = Join-Path $Output 'docker'
    Remove-Item -Recurse -Force $context -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path $context | Out-Null

    Invoke-Native 'Publish server (linux-x64)' {
        dotnet publish (Join-Path $root 'Lapis.Server' 'Lapis.Server.csproj') `
            -c $Configuration --self-contained --runtime linux-x64 @versionArgs `
            -o (Join-Path $context 'published-amd64')
    }

    foreach ($file in 'Dockerfile', 'entrypoint.sh', 'steamcmd.sh') {
        Copy-Item (Join-Path $root 'Lapis.Server' $file) $context
    }

    Invoke-Native 'Build server image (linux/amd64)' {
        docker build --platform linux/amd64 -t "${ImageName}:v$lapis" -t "${ImageName}:latest" $context
    }
}

# --- Launcher archives ------------------------------------------------------------------------

# ELF binaries and shared libraries, by their magic number (names like Lapis.Launcher have a dot)
function Test-Elf([string] $path) {
    $stream = [IO.File]::OpenRead($path)
    try {
        $magic = [byte[]]::new(4)
        $stream.Read($magic, 0, 4) -eq 4 -and $magic[0] -eq 0x7F -and $magic[1] -eq 0x45 -and $magic[2] -eq 0x4C -and $magic[3] -eq 0x46
    }
    finally { $stream.Dispose() }
}

# Writes a .tar.gz with Unix modes, so the Linux launcher stays executable even when built on Windows
function New-TarGz([string] $source, [string] $destination, [string] $topFolder) {
    Remove-Item -Force $destination -ErrorAction SilentlyContinue
    $file = [IO.File]::Create($destination)
    try {
        $gzip = [IO.Compression.GZipStream]::new($file, [IO.Compression.CompressionLevel]::Optimal)
        $tar = [System.Formats.Tar.TarWriter]::new($gzip, [System.Formats.Tar.TarEntryFormat]::Pax, $false)
        try {
            foreach ($item in Get-ChildItem -LiteralPath $source -Recurse -File) {
                $relative = [IO.Path]::GetRelativePath($source, $item.FullName).Replace('\', '/')
                $entry = [System.Formats.Tar.PaxTarEntry]::new([System.Formats.Tar.TarEntryType]::RegularFile, "$topFolder/$relative")
                $executable = $item.Name -like '*.sh' -or (Test-Elf $item.FullName)
                $entry.Mode = if ($executable) { [IO.UnixFileMode]'UserRead,UserWrite,UserExecute,GroupRead,GroupExecute,OtherRead,OtherExecute' }
                              else { [IO.UnixFileMode]'UserRead,UserWrite,GroupRead,OtherRead' }
                $entry.ModificationTime = $item.LastWriteTimeUtc
                $stream = $item.OpenRead()
                try { $entry.DataStream = $stream; $tar.WriteEntry($entry) } finally { $stream.Dispose() }
            }
        }
        finally { $tar.Dispose(); $gzip.Dispose() }
    }
    finally { $file.Dispose() }
}

if (-not $SkipLauncher) {
    $launcherProject = Join-Path $root 'Lapis.Launcher' 'Lapis.Launcher.csproj'
    $singleFile = @(
        '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:IncludeAllContentForSelfExtract=true', '-p:EnableCompressionInSingleFile=true', '-p:DebugType=embedded'
    )

    foreach ($rid in 'win-x64', 'linux-x64') {
        $publish = Join-Path $Output "launcher-$rid"
        Remove-Item -Recurse -Force $publish -ErrorAction SilentlyContinue

        $publishArgs = @($launcherProject, '-c', $Configuration, '--self-contained', '--runtime', $rid) + $versionArgs + $singleFile + @('-o', $publish)

        $fetchP2P = { & (Join-Path $PSScriptRoot 'fetch-lapis-p2p.ps1') -Runtime $rid -PublishDir $publish }

        if ($rid -eq 'win-x64') {
            # The launcher's build publishes its x86 packaging worker itself (Windows only). It is Native
            # AOT, which needs the MSVC build tools; without them, fall back to a self-contained worker.
            Write-Host "==> Publish launcher ($rid)" -ForegroundColor Cyan
            dotnet publish @publishArgs
            if ($LASTEXITCODE -ne 0) {
                Write-Warning 'Publishing with the Native AOT packaging worker failed (MSVC build tools missing?); retrying with a self-contained worker (-p:PackagingWorkerAot=false).'
                Invoke-Native "Publish launcher ($rid, self-contained worker)" { dotnet publish @publishArgs -p:PackagingWorkerAot=false }
            }

            if (-not (Get-ChildItem (Join-Path $publish 'Data' 'Libraries' 'Packaging') -Recurse -Filter 'Lapis.Packaging.Worker*.exe' -ErrorAction SilentlyContinue)) {
                Write-Warning 'No x86 packaging worker in the win-x64 build (workers only build on Windows); game packaging will not work for 32-bit installers.'
            }

            & $fetchP2P

            $zip = Join-Path $Output "Lapis-win-x64-v$lapis.zip"
            Remove-Item -Force $zip -ErrorAction SilentlyContinue
            [IO.Compression.ZipFile]::CreateFromDirectory($publish, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
            Write-Host "    $zip"
        }
        else {
            Invoke-Native "Publish launcher ($rid)" { dotnet publish @publishArgs }
            & $fetchP2P

            $tarGz = Join-Path $Output "Lapis-linux-x64-v$lapis.tar.gz"
            New-TarGz $publish $tarGz 'Lapis'
            Write-Host "    $tarGz"
        }
    }
}

Write-Host "Done: Lapis v$lapis" -ForegroundColor Green
