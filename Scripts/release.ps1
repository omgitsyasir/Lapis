<#
.SYNOPSIS
    Releases Lapis: fast-forwards main to dev, pushes both branches, then pushes the lapis-vX.Y.Z tag on its own.

.DESCRIPTION
    Run from anywhere in the repository, on a clean dev that holds the release (LapisVersion in
    Lapis.Version.props already bumped and committed). The script

      1. checks the working tree is clean, dev is checked out and up to date with origin/dev,
         and main can fast-forward to dev;
      2. checks the tag lapis-v<LapisVersion> isn't taken, locally or on origin;
      3. fast-forwards main to dev and pushes main and dev;
      4. creates the annotated tag on dev and pushes it in a separate git push, so GitHub starts
         Lapis Release for it (GitHub skips tag triggers when one push carries too many refs).

    Lapis tags carry a lapis- prefix: upstream LANCommander used v0.0.1-v0.9.1 and v1.x/v2.x, so a bare
    v0.1.1 names upstream's code.

.PARAMETER DryRun
    Runs every check and prints the commands that would change refs or push, without running them.

.EXAMPLE
    pwsh Scripts/release.ps1 -DryRun
    pwsh Scripts/release.ps1
#>
[CmdletBinding()]
param(
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Invoke-Git {
    param([Parameter(ValueFromRemainingArguments)][string[]]$Arguments)

    $output = & git @Arguments 2>&1

    if ($LASTEXITCODE -ne 0) {
        throw "git $($Arguments -join ' ') failed:`n$($output -join "`n")"
    }

    return $output
}

function Invoke-Change {
    param([string]$Description, [string[]]$Arguments)

    if ($DryRun) {
        Write-Host "[dry run] git $($Arguments -join ' ')" -ForegroundColor Yellow
        return
    }

    Write-Host $Description -ForegroundColor Cyan
    & git @Arguments

    if ($LASTEXITCODE -ne 0) {
        throw "git $($Arguments -join ' ') failed."
    }
}

function Stop-Release([string]$Message) {
    Write-Host "Release stopped: $Message" -ForegroundColor Red
    exit 1
}

$root = (Invoke-Git rev-parse --show-toplevel | Select-Object -First 1).Trim()
Set-Location $root

# 1. Clean tree, on dev, in step with origin
if (& git status --porcelain) {
    Stop-Release 'the working tree has uncommitted changes. Commit or stash them first.'
}

$branch = (Invoke-Git branch --show-current | Select-Object -First 1)
if ($branch -ne 'dev') {
    Stop-Release "dev must be checked out (on '$branch')."
}

[xml]$props = Get-Content (Join-Path $root 'Lapis.Version.props') -Raw
$version = ($props.Project.PropertyGroup | ForEach-Object { $_.LapisVersion } | Where-Object { $_ } | Select-Object -First 1)
if (-not $version) {
    Stop-Release 'no <LapisVersion> in Lapis.Version.props.'
}
$version = $version.Trim()
$tag = "lapis-v$version"

Write-Host "Releasing Lapis $version as $tag" -ForegroundColor Green

Invoke-Git fetch origin --prune | Out-Null

$dev = (Invoke-Git rev-parse dev | Select-Object -First 1).Trim()

& git rev-parse -q --verify refs/remotes/origin/dev *> $null
if ($LASTEXITCODE -eq 0) {
    & git merge-base --is-ancestor origin/dev dev
    if ($LASTEXITCODE -ne 0) {
        Stop-Release 'origin/dev has commits dev lacks. Pull (or rebase) dev first.'
    }
}

foreach ($ref in 'main', 'origin/main') {
    & git rev-parse -q --verify $ref *> $null
    if ($LASTEXITCODE -ne 0) { continue }

    & git merge-base --is-ancestor $ref dev
    if ($LASTEXITCODE -ne 0) {
        Stop-Release "$ref has commits dev lacks, so main can't fast-forward to dev. Merge main into dev first."
    }
}

# 2. The tag must be free (or already this commit, locally only, from an earlier interrupted run)
$remoteTag = Invoke-Git ls-remote --tags origin "refs/tags/$tag"
if ($remoteTag) {
    Stop-Release "$tag already exists on origin. Bump LapisVersion in Lapis.Version.props for a new release, or re-run Lapis Release on the tag from GitHub."
}

$tagExists = $false
& git rev-parse -q --verify "refs/tags/$tag" *> $null
if ($LASTEXITCODE -eq 0) {
    $tagged = (Invoke-Git rev-parse "refs/tags/$tag^{commit}" | Select-Object -First 1).Trim()
    if ($tagged -ne $dev) {
        Stop-Release "a local tag $tag points at $tagged, not dev ($dev). Delete it with: git tag -d $tag"
    }
    $tagExists = $true
}

# 3. main = dev, then both branches up
Invoke-Change 'Fast-forwarding main to dev' @('branch', '-f', 'main', 'dev')
Invoke-Change 'Pushing main and dev' @('push', 'origin', 'refs/heads/main:refs/heads/main', 'refs/heads/dev:refs/heads/dev')

# 4. The tag, alone in its own push
if (-not $tagExists) {
    Invoke-Change "Tagging $tag" @('tag', '-a', $tag, '-m', "Lapis v$version", 'dev')
}
Invoke-Change "Pushing $tag" @('push', 'origin', "refs/tags/${tag}:refs/tags/$tag")

$url = (Invoke-Git remote get-url origin | Select-Object -First 1).Trim() -replace '\.git$', '' -replace '^git@github\.com:', 'https://github.com/'
Write-Host ''
Write-Host "Done$(if ($DryRun) { ' (dry run: nothing changed)' }). Lapis Release: $url/actions/workflows/lapis-release.yml" -ForegroundColor Green
