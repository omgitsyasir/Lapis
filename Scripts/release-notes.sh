#!/usr/bin/env bash
# Writes a Lapis release's notes (Markdown) to stdout; release.yml's "Release notes" step. Run from the repository
# root, with full history, and TAG (lapis-vX.Y.Z), VERSION (LapisVersion) and BASE (LANCommander base version) set.
# Locally: TAG=lapis-v0.2.0 VERSION=0.2.0 BASE=2.2.1 bash Scripts/release-notes.sh
#
# Changes are the commits since the previous lapis-v* release tag, grouped by the area their files touch
# (LANCommander.* paths are the same projects before the Stage 1D rename).
set -euo pipefail

: "${TAG:?}" "${VERSION:?}" "${BASE:?}"
REPO="${GITHUB_REPOSITORY:-omgitsyasir/Lapis}"
SERVER="${GITHUB_SERVER_URL:-https://github.com}"
IMAGE="${IMAGE:-ghcr.io/omgitsyasir/lapis-server}"

PREVIOUS=$(git describe --tags --abbrev=0 --match 'lapis-v*' "$TAG^" 2>/dev/null || true)
RANGE="${PREVIOUS:+$PREVIOUS..}$TAG"
API=$(sed -n 's:.*<LapisApiVersion>\([^<]*\)</LapisApiVersion>.*:\1:p' Lapis.Version.props | head -n 1)

# The area a commit belongs to, from the files it touches
area() {
  local files launcher=0 server=0 sdk=0 ci=0 docs=0 other=0
  files=$(git show --no-renames --format= --name-only "$1")
  while IFS= read -r f; do
    case "$f" in
      '') ;;
      Lapis.Launcher*|Lapis.Packaging*|Lapis.Custom.WinePipeRelay/*|build/*|LANCommander.Launcher*|LANCommander.Packaging*|LANCommander.Custom.WinePipeRelay/*) launcher=1 ;;
      Lapis.Server*|Lapis.CompletionGenerator/*|LANCommander.Server*) server=1 ;;
      Lapis.SDK*|Lapis.Custom.Contracts/*|Lapis.PluginManagement/*|LANCommander.SDK*|LANCommander.Custom.Contracts/*) sdk=1 ;;
      .github/*|Scripts/*|Directory.*|Lapis.Version.props|*.slnx) ci=1 ;;
      *.md) docs=1 ;;
      *) other=1 ;;
    esac
  done <<< "$files"
  if   [ $((launcher + server + sdk)) -gt 1 ]; then echo "Launcher and server"
  elif [ $launcher = 1 ]; then echo "Launcher"
  elif [ $server = 1 ]; then echo "Server"
  elif [ $sdk = 1 ]; then echo "SDK and contracts"
  elif [ $ci = 1 ]; then echo "Build and release"
  elif [ $docs = 1 ]; then echo "Documentation"
  else echo "Other"
  fi
}

declare -A BY_AREA
while IFS=$'\t' read -r sha subject; do
  [ -n "$sha" ] || continue
  a=$(area "$sha")
  BY_AREA[$a]+="- $subject ([\`${sha::8}\`]($SERVER/$REPO/commit/$sha))"$'\n'
done < <(git log --no-merges --reverse --format='%H%x09%s' "$RANGE")

cat <<EOF
Lapis **v$VERSION**, based on LANCommander v$BASE (API version $API).

## Downloads

| Asset | What it is |
|---|---|
| \`Lapis-Setup-$VERSION-win-x64.exe\` | Installer for Windows x64 (per user, no admin rights; upgrades in place, and Lapis updates itself from it) |
| \`Lapis-win-x64-v$VERSION.zip\` | Launcher for Windows x64 (self-contained; unzip and run \`Lapis.Launcher.exe\`) |
| \`Lapis-linux-x64-v$VERSION.tar.gz\` | Launcher for Linux x64, including SteamOS (self-contained; run \`Lapis/Lapis.Launcher\`) |
| \`LANCommander.Launcher-*-x64-v$BASE.zip\` | The same launchers under the names the server's launcher updater looks for |

## Server

\`\`\`
docker pull $IMAGE:v$VERSION
\`\`\`

## Changes
EOF

if [ ${#BY_AREA[@]} -eq 0 ]; then
  echo
  echo "No changes since ${PREVIOUS:-the start}."
fi
for a in "Launcher and server" "Launcher" "Server" "SDK and contracts" "Build and release" "Documentation" "Other"; do
  [ -n "${BY_AREA[$a]:-}" ] || continue
  printf '\n### %s\n\n%s' "$a" "${BY_AREA[$a]}"
done

if [ -n "$PREVIOUS" ]; then
  printf '\n**Full changelog:** %s/%s/compare/%s...%s\n' "$SERVER" "$REPO" "$PREVIOUS" "$TAG"
fi
