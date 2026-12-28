#!/usr/bin/env bash
set -euo pipefail

cd "$(dirname "$0")"
case "${1:-$(uname -m)}" in
  arm64|osx-arm64) rid=osx-arm64 ;;
  x86_64|osx-x64) rid=osx-x64 ;;
  *) printf '%s\n' 'Укажите arm64 или x86_64.' >&2; exit 2 ;;
esac

bundle="dist/${rid}/Focus.app"
mkdir -p "$bundle/Contents/MacOS"
dotnet publish Focus.csproj -c Release -r "$rid" --self-contained true -o "$bundle/Contents/MacOS"
cp Info.plist "$bundle/Contents/Info.plist"
chmod +x "$bundle/Contents/MacOS/Focus"
codesign --force --deep --sign - "$bundle"
codesign --verify --deep --strict "$bundle"
printf '%s\n' "$PWD/$bundle"
