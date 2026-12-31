#!/usr/bin/env bash
# Collects libjxl and the shared libraries it loads (libjxl_cms and the three
# Brotli libraries) from a CMake build tree into one flat directory, so that
# the set is self-contained: every library finds the others in its own folder.
#
# Usage: tools/collect-libjxl.sh <libjxl-build-dir> <out-dir>
#
# libjxl itself is stored under the bare name the P/Invoke asks for
# (libjxl.so / libjxl.dylib). Each companion is stored under the name its
# dependents ask for: the SONAME on Linux, the install name on macOS.
#
# Linux: the build must be configured with
#   -DCMAKE_BUILD_WITH_INSTALL_RPATH=ON '-DCMAKE_INSTALL_RPATH=$ORIGIN'
# macOS: install names and rpaths are rewritten here (Brotli's CMakeLists
# gives its libraries an absolute install name), then the files are re-signed.
#
# Used by .github/workflows/build-libjxl.yml and tools/build-libjxl.ps1.
# Windows is handled by those callers directly (plain DLL copies).

set -euo pipefail

build="${1:?usage: $0 <libjxl-build-dir> <out-dir>}"
out="${2:?usage: $0 <libjxl-build-dir> <out-dir>}"

companions=(libjxl_cms libbrotlicommon libbrotlidec libbrotlienc)

# Prints the real (non-symlink) versioned library for a stem.
find_lib() {
  local stem="$1" pattern="$2" found
  found=$(find "$build" -name "$pattern" -type f -print -quit)
  if [ -z "$found" ]; then
    echo "error: $stem ($pattern) not found under $build" >&2
    exit 1
  fi
  printf '%s\n' "$found"
}

mkdir -p "$out"

case "$(uname -s)" in
  Linux)
    soname() { objdump -p "$1" | awk '$1 == "SONAME" { print $2 }'; }

    cp "$(find_lib libjxl 'libjxl.so.*')" "$out/libjxl.so"
    for stem in "${companions[@]}"; do
      src=$(find_lib "$stem" "$stem.so.*")
      name=$(soname "$src")
      if [ -z "$name" ]; then echo "error: $src has no SONAME" >&2; exit 1; fi
      cp "$src" "$out/$name"
    done

    for f in "$out"/*; do
      if ! objdump -p "$f" | grep -Eq '^ *(RUNPATH|RPATH) .*\$ORIGIN'; then
        echo "error: $(basename "$f") has no \$ORIGIN run path; configure libjxl with" >&2
        echo "  -DCMAKE_BUILD_WITH_INSTALL_RPATH=ON '-DCMAKE_INSTALL_RPATH=\$ORIGIN'" >&2
        exit 1
      fi
    done
    ;;

  Darwin)
    cp "$(find_lib libjxl 'libjxl.*.dylib')" "$out/libjxl.dylib"
    for stem in "${companions[@]}"; do
      src=$(find_lib "$stem" "$stem.*.dylib")
      name=$(basename "$(otool -D "$src" | tail -n 1)")
      cp "$src" "$out/$name"
    done

    for f in "$out"/*.dylib; do
      chmod u+w "$f"
      install_name_tool -id "@rpath/$(basename "$f")" "$f"

      # Point every dependency that is part of the set at @rpath/<name>.
      otool -L "$f" | tail -n +2 | awk '{ print $1 }' | while read -r dep; do
        base=$(basename "$dep")
        if [ -e "$out/$base" ] && [ "$dep" != "@rpath/$base" ]; then
          install_name_tool -change "$dep" "@rpath/$base" "$f"
        fi
      done

      # Leave @loader_path as the only run path (drops build-tree paths).
      has_loader_path=0
      while read -r rpath; do
        if [ "$rpath" = "@loader_path" ]; then
          has_loader_path=1
        else
          install_name_tool -delete_rpath "$rpath" "$f"
        fi
      done < <(otool -l "$f" | awk '/LC_RPATH/ { getline; getline; print $2 }')
      if [ "$has_loader_path" -eq 0 ]; then
        install_name_tool -add_rpath @loader_path "$f"
      fi

      # install_name_tool invalidates the ad-hoc signature arm64 requires.
      codesign --force --sign - "$f"
    done
    ;;

  *)
    echo "error: unsupported platform $(uname -s)" >&2
    exit 1
    ;;
esac

echo "collected into $out:"
ls -l "$out"
