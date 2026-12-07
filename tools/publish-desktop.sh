#!/usr/bin/env bash
# Publishes the desktop host and its recognition worker into one clean, relocatable folder.
#
# Publishes into a temporary staging directory first, verifies all binaries and license bundles,
# and then swaps cleanly into <out> so stale files from previous builds (such as legacy TPNA_V2
# binaries) can never linger in the published output.
set -euo pipefail

cd "$(dirname "$0")/.."

out="${1:-publish}"
out="${out%/}"
staging="${out}.staging"

cleanup() {
    rm -rf "$staging"
}
trap cleanup EXIT

rm -rf "$staging"
mkdir -p "$staging"

dotnet publish src/Argent.Recognition.Worker \
    -c Release -r win-x64 --self-contained false -p:PublishSingleFile=false \
    -o "$staging/worker"

dotnet publish src/Argent.Desktop \
    -c Release -r win-x64 --self-contained false -p:PublishSingleFile=false \
    -o "$staging"

test -f "$staging/Argent.Desktop.exe"
test -f "$staging/worker/Argent.Recognition.Worker.exe"
test -d "$staging/worker/occt"
test -n "$(find "$staging/worker/occt" -maxdepth 1 -name '*.dll' -print -quit)"

# Resolve the NuGet package cache (honoring NUGET_PACKAGES) and the exact OcctSharp version
# pinned in Argent.Recognition.Worker.csproj so the license bundle matches the shipped DLLs.
if [[ -n "${NUGET_PACKAGES:-}" ]]; then
    if command -v cygpath >/dev/null 2>&1; then
        nuget_root="$(cygpath -u "$NUGET_PACKAGES")"
    else
        nuget_root="$NUGET_PACKAGES"
    fi
else
    nuget_root="$HOME/.nuget/packages"
fi

occt_version="$(sed -n 's/.*Include="OcctSharp"[^>]*Version="\([^"]*\)".*/\1/p' src/Argent.Recognition.Worker/Argent.Recognition.Worker.csproj | head -n 1 | tr -d '\r')"
if [[ -z "$occt_version" ]]; then
    echo "error: could not parse OcctSharp package version from src/Argent.Recognition.Worker/Argent.Recognition.Worker.csproj" >&2
    exit 1
fi

native_pkg="$nuget_root/occtsharp.native.win-x64/$occt_version"
wrapper_pkg="$nuget_root/occtsharp/$occt_version"
test -d "$native_pkg/licenses"
test -f "$wrapper_pkg/LICENSE"

rm -rf "$staging/worker/licenses"
cp -r "$native_pkg/licenses" "$staging/worker/licenses"
cp "$wrapper_pkg/LICENSE" "$staging/worker/licenses/OcctSharp-LICENSE.txt"

# Copy top-level project license and third-party notices into the publish root.
test -f "LICENSE"
test -f "THIRD-PARTY-NOTICES.md"
cp "LICENSE" "$staging/LICENSE"
cp "THIRD-PARTY-NOTICES.md" "$staging/THIRD-PARTY-NOTICES.md"

# Clean swap into target output directory.
rm -rf "$out"
mv "$staging" "$out"

echo "published: $out (OcctSharp $occt_version)"
