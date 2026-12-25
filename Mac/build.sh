#!/bin/bash
# Builds dist/NetTurnstile-<version>-Mac.dmg, for Apple silicon and Intel. Run it on a Mac.
# Needs the .NET 10 SDK with the macos workload (dotnet workload install macos) and Xcode 26.0.
set -euo pipefail
cd "$(dirname "$0")/.."

version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' NetTurnstile.csproj)
work=$(mktemp -d)
trap 'rm -rf "$work" Mac/countries.csv.gz' EXIT

# The country list is not kept in the repository. Every release ships the one that is current on the day it is built.
# It comes from https://github.com/sapics/ip-location-db (server-country, public domain).
source=https://github.com/sapics/ip-location-db/releases/download
{
  echo "# $(date -u +%Y-%m-%d)"
  for list in server-country-ipv4.csv server-country-ipv6.csv; do
    curl -fsSL --retry 3 "$source/latest/$list" -o "$work/$list"
    published=$(curl -fsSL --retry 3 "$source/checksum/$list.sha256" | cut -d' ' -f1)
    echo "$published  $work/$list" | shasum -a 256 -c - >&2
    cat "$work/$list"
    echo
  done
} | gzip -9 > Mac/countries.csv.gz

# Without debug information the files do not carry the path of the folder they were built in.
rm -rf Mac/bin/Release Mac/obj/Release
dotnet build Mac/NetTurnstile.Mac.csproj -c Release -p:DebugType=none -p:DebugSymbols=false --nologo
app=Mac/bin/Release/net10.0-macos26.0/NetTurnstile.app
codesign --verify --deep --strict "$app"

mkdir -p dist "$work/disk"
cp -R "$app" "$work/disk/"
ln -s /Applications "$work/disk/Applications"
dmg="dist/NetTurnstile-$version-Mac.dmg"
rm -f "$dmg" "$dmg.sha256"
hdiutil create -volname NetTurnstile -srcfolder "$work/disk" -format ULFO -quiet "$dmg"
(cd dist && shasum -a 256 "$(basename "$dmg")" | tee "$(basename "$dmg").sha256")
ls -lh "$dmg"
