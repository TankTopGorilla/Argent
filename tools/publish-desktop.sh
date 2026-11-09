#!/usr/bin/env bash
# Publishes the desktop host and its recognition worker into one relocatable folder.
#
# The worker is published FIRST, to <out>/worker: that is exactly where WorkerPathResolver
# looks beside the desktop exe, and publishing the app afterwards does not remove it.
# The worker's own Occt.NET build targets copy occt/x64 next to the worker, so the native
# DLLs travel with the folder and the published app needs no repo checkout.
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
test -n "$(find "$out/worker/occt/x64" -name '*.dll' -print -quit)"

echo "published: $out"
