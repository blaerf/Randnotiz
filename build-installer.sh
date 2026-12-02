#!/usr/bin/env bash
# Baut App und Installer für x64 und ARM64. Läuft unter Linux; braucht .NET 10 SDK (Microsoft) und makensis.
set -euo pipefail
cd "$(dirname "$0")"
DOTNET=${DOTNET:-dotnet}
VERSION=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)
mkdir -p artifacts
for arch in ${ARCHS:-x64 arm64}; do
  rm -rf "artifacts/app-win-$arch"
  "$DOTNET" publish src/Randnotiz.App -c Release -r "win-$arch" --self-contained -o "artifacts/app-win-$arch" -p:DebugType=none
  makensis -V2 -INPUTCHARSET UTF8 -DARCH="$arch" -DVERSION="$VERSION" -DSOURCE="../artifacts/app-win-$arch" \
    -DOUTFILE="../artifacts/Randnotiz-$VERSION-$arch-Setup.exe" installer/Randnotiz.nsi
done
