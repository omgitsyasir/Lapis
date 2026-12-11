<#
.SYNOPSIS
    Downloads the pinned lapis-p2p release binary (standard tier), verifies it against the release's SHA256SUMS and
    places it where Lapis.Launcher.Drivers.P2P looks for it: <PublishDir>/Data/Libraries/lapis-p2p[.exe], with the
    sha256sum-format sidecar <name>.sha256 the launcher re-checks at every start (P2PBinary.Check).

.DESCRIPTION
    Source: https://github.com/omgitsyasir/lapis-p2p/releases/tag/v<Version>, asset lapis-p2p_v<Version>_<os>_amd64[.exe].
    Nothing is built, vendored or added as a submodule: the binary is an external pinned download. A hash that isn't
    in SHA256SUMS, or doesn't match, fails the script and leaves nothing in the destination.

    Keep -Version in step with P2POptions.PinnedVersion (Lapis.Launcher.Drivers.P2P/P2PDaemon.cs); a test checks it.

.EXAMPLE
    pwsh Scripts/fetch-lapis-p2p.ps1 -Runtime win-x64 -PublishDir launcher-publish/win-x64
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [ValidateSet('win-x64', 'linux-x64')] [string] $Runtime,
    [Parameter(Mandatory)] [string] $PublishDir,
    [string] $Version = '0.1.0',
    [string] $Repository = 'omgitsyasir/lapis-p2p'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$windows = $Runtime -eq 'win-x64'
$asset = if ($windows) { "lapis-p2p_v${Version}_windows_amd64.exe" } else { "lapis-p2p_v${Version}_linux_amd64" }
$target = if ($windows) { 'lapis-p2p.exe' } else { 'lapis-p2p' }
$base = "https://github.com/$Repository/releases/download/v$Version"

$libraries = Join-Path $PublishDir 'Data' 'Libraries'
$destination = Join-Path $libraries $target

# Already placed and still matching its sidecar: nothing to do (the installer script and the CI action both call this)
if ((Test-Path $destination) -and (Test-Path "$destination.sha256")) {
    $have = (Get-FileHash -Algorithm SHA256 -LiteralPath $destination).Hash.ToLowerInvariant()
    if ((Get-Content -Raw "$destination.sha256") -match $have) {
        Write-Host "lapis-p2p v$Version already in $libraries"
        return
    }
}

$work = Join-Path ([IO.Path]::GetTempPath()) ("lapis-p2p-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null

try {
    function Get-Download([string] $name) {
        $file = Join-Path $work $name
        for ($attempt = 1; $attempt -le 3; $attempt++) {
            try { Invoke-WebRequest -Uri "$base/$name" -OutFile $file -UseBasicParsing; return $file }
            catch { if ($attempt -eq 3) { throw }; Start-Sleep -Seconds (5 * $attempt) }
        }
    }

    Write-Host "==> lapis-p2p v$Version ($asset)"
    $sums = Get-Download 'SHA256SUMS'
    $binary = Get-Download $asset

    # sha256sum format: "<hex>  <name>" (a leading * marks binary mode)
    $line = Get-Content $sums | Where-Object { $_ -match "^\s*([0-9a-fA-F]{64})\s+\*?$([regex]::Escape($asset))\s*$" } | Select-Object -First 1
    if (-not $line) { throw "SHA256SUMS has no entry for $asset" }
    $expected = ($Matches[1]).ToLowerInvariant()

    $actual = (Get-FileHash -Algorithm SHA256 -LiteralPath $binary).Hash.ToLowerInvariant()
    if ($actual -ne $expected) { throw "$asset doesn't match SHA256SUMS (expected $expected, got $actual)" }

    New-Item -ItemType Directory -Force -Path $libraries | Out-Null
    Copy-Item -LiteralPath $binary -Destination $destination -Force
    Set-Content -LiteralPath "$destination.sha256" -Value "$expected  $target" -Encoding ascii -NoNewline

    if (-not $windows -and -not $IsWindows) { & chmod +x $destination }

    Write-Host "    verified $expected"
    Write-Host "    $destination"
}
finally {
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
