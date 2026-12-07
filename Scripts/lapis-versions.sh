#!/usr/bin/env bash
# Works out the versions for a Lapis release (lapis-release.yml's Versions step). Run from the repository
# root with TAG set to the lapis-vX.Y.Z tag; writes tag, version, base_version and is_prerelease to
# $GITHUB_OUTPUT (or prints them when it isn't set).
#
#   version       LapisVersion from Lapis.Version.props; must match the tag
#   base_version  the LANCommander base version the assemblies and upstream-named artifacts carry:
#                 Directory.Build.props, else a <Version> in the server or launcher csproj, else the
#                 newest upstream v1+ release tag reachable from HEAD
set -euo pipefail

: "${TAG:?TAG must be the lapis-vX.Y.Z tag}"
OUT="${GITHUB_OUTPUT:-/dev/stdout}"

case "$TAG" in
  lapis-v*) ;;
  *) echo "::error::$TAG is not a lapis-v* tag"; exit 1 ;;
esac

# The first <Name>value</Name> in a file, or nothing
read_property() {
  [ -f "$2" ] || return 0
  sed -n "s:.*<$1>\([^<]*\)</$1>.*:\1:p" "$2" | head -n 1 | tr -d '[:space:]'
}

if [ ! -f Lapis.Version.props ]; then
  echo "::error::$TAG points at a commit without Lapis.Version.props, so it isn't a Lapis release commit (is it an upstream tag?)"
  exit 1
fi

LAPIS=$(read_property LapisVersion Lapis.Version.props)

if [ -z "$LAPIS" ]; then
  echo "::error::No <LapisVersion> in Lapis.Version.props"
  exit 1
fi

if [ "lapis-v$LAPIS" != "$TAG" ]; then
  echo "::error::Tag $TAG doesn't match LapisVersion $LAPIS in Lapis.Version.props (expected lapis-v$LAPIS)"
  exit 1
fi

BASE=$(read_property Version Directory.Build.props)
[ -n "$BASE" ] || BASE=$(read_property Version LANCommander.Server/LANCommander.Server.csproj)
[ -n "$BASE" ] || BASE=$(read_property Version LANCommander.Launcher/LANCommander.Launcher.csproj)
if [ -z "$BASE" ]; then
  BASE=$(git describe --tags --abbrev=0 --match 'v[1-9]*' 2>/dev/null || true)
  BASE=${BASE#v}
fi

if [ -z "$BASE" ]; then
  echo "::error::Could not find the LANCommander base version (Directory.Build.props, the csproj files or an upstream v1+ tag)"
  exit 1
fi

if [[ "$LAPIS" == *-* ]]; then PRERELEASE=true; else PRERELEASE=false; fi

{
  echo "tag=$TAG"
  echo "version=$LAPIS"
  echo "base_version=$BASE"
  echo "is_prerelease=$PRERELEASE"
} >> "$OUT"

echo "Lapis $LAPIS ($TAG), based on LANCommander $BASE"
