#!/usr/bin/env bash
# Asserts that a DngSharp.Dng.Sdk .nupkg carries the native libjxl runtime
# assets for every supported RID, and that no native library leaked into
# lib/<tfm>/ (where NuGet would treat it as a managed reference).
#
# Usage: tools/verify-nuget-native.sh <path-to.nupkg>
#
# Used by .github/workflows/publish.yml (pack-sdk-nuget job); runnable
# locally against any packed .nupkg.

set -euo pipefail

nupkg="${1:?usage: $0 <path-to.nupkg>}"
if [ ! -f "$nupkg" ]; then
  echo "error: $nupkg not found" >&2
  exit 1
fi

# Entry names only, one per line. zipinfo -1 prints bare paths; fall back to
# parsing `unzip -l` if zipinfo is unavailable.
if command -v zipinfo >/dev/null 2>&1; then
  entries=$(zipinfo -1 "$nupkg")
else
  entries=$(unzip -Z1 "$nupkg")
fi

required=(
  "runtimes/win-x64/native/jxl.dll"
  "runtimes/win-x64/native/jxl_cms.dll"
  "runtimes/win-x64/native/brotlicommon.dll"
  "runtimes/win-x64/native/brotlidec.dll"
  "runtimes/win-x64/native/brotlienc.dll"
  # Linux / macOS companions carry the name their dependents ask for (the
  # SONAME / install name), so these change with the libjxl / Brotli ABI.
  "runtimes/linux-x64/native/libjxl.so"
  "runtimes/linux-x64/native/libjxl_cms.so.0.11"
  "runtimes/linux-x64/native/libbrotlicommon.so.1"
  "runtimes/linux-x64/native/libbrotlidec.so.1"
  "runtimes/linux-x64/native/libbrotlienc.so.1"
  "runtimes/osx-arm64/native/libjxl.dylib"
  "runtimes/osx-arm64/native/libjxl_cms.0.11.dylib"
  "runtimes/osx-arm64/native/libbrotlicommon.1.dylib"
  "runtimes/osx-arm64/native/libbrotlidec.1.dylib"
  "runtimes/osx-arm64/native/libbrotlienc.1.dylib"
)

status=0
for path in "${required[@]}"; do
  if grep -Fxq "$path" <<<"$entries"; then
    echo "ok       $path"
  else
    echo "MISSING  $path" >&2
    status=1
  fi
done

# Native binaries must never sit in lib/: NuGet would hand them to the
# compiler as references and break consumer builds.
leaked=$(grep -E '^lib/[^/]+/.*\.(so(\.[0-9.]+)?|dylib)$|^lib/[^/]+/(jxl|jxl_cms|brotli[a-z]*)\.dll$' <<<"$entries" || true)
if [ -n "$leaked" ]; then
  echo "native libraries leaked into lib/:" >&2
  echo "$leaked" >&2
  status=1
fi

if [ "$status" -ne 0 ]; then
  echo "error: $nupkg is missing native libjxl assets (see pathomas/dngSharp#8, #21)" >&2
  exit 1
fi
echo "all native libjxl assets present in $nupkg"
