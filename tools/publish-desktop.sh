#!/usr/bin/env bash
# Publishes the desktop host and its recognition worker into one relocatable folder.
#
# The worker is published FIRST, to <out>/worker: that is exactly where WorkerPathResolver
# looks beside the desktop exe, and publishing the app afterwards does not remove it.
# The worker's OcctSharp build copies the OCCT 8.0.1 natives into occt/ next to the worker,
# so the DLLs travel with the folder and the published app needs no repo checkout. The
# wrapper and native packages carry their own licence/notice bundle; it is copied into
# <out>/worker/licenses so a redistributed folder keeps the notices with the binaries.
set -euo pipefail

cd "$(dirname "$0")/.."

out="${1:-publish}"

dotnet publish src/TPNA_V2.Recognition.Worker \
    -c Release -r win-x64 --self-contained false -p:PublishSingleFile=false \
    -o "$out/worker"

dotnet publish src/TPNA_V2.Desktop \
    -c Release -r win-x64 --self-contained false -p:PublishSingleFile=false \
    -o "$out"

test -f "$out/TPNA_V2.Desktop.exe"
test -f "$out/worker/TPNA_V2.Recognition.Worker.exe"
test -d "$out/worker/occt"
test -n "$(find "$out/worker/occt" -maxdepth 1 -name '*.dll' -print -quit)"

# Licence bundle: OcctSharp (MIT wrapper) + OcctSharp.Native (OCCT LGPL-2.1 + exception,
# Qt/FFmpeg/FreeImage/FreeType/oneTBB/jemalloc/OpenVR notices). Copy from the restore cache
# so the published folder is self-describing; fail loudly rather than ship without notices.
native_pkg="$(ls -d "$HOME/.nuget/packages/occtsharp.native.win-x64"/* | sort -V | tail -1)"
wrapper_pkg="$(ls -d "$HOME/.nuget/packages/occtsharp"/* | sort -V | tail -1)"
test -d "$native_pkg/licenses"
rm -rf "$out/worker/licenses"
cp -r "$native_pkg/licenses" "$out/worker/licenses"
cp "$wrapper_pkg/LICENSE" "$out/worker/licenses/OcctSharp-LICENSE.txt"

echo "published: $out"
