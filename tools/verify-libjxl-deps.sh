#!/usr/bin/env bash
# Asserts that a directory of libjxl native libraries (as produced by
# tools/collect-libjxl.sh, or runtimes/<rid>/native/ of an unpacked nupkg) is
# self-contained on Linux or macOS: copied to a folder of its own, every
# library resolves all of its dependencies either inside that folder or to
# the C / C++ runtime of the system, and needs no newer system than intended.
#
# Usage: tools/verify-libjxl-deps.sh <dir>
#
# Limits (override through the environment):
#   JXL_MAX_GLIBC   newest glibc symbol version allowed (default 2.39)
#   JXL_MAX_MACOS   newest macOS deployment target allowed (default 14.0)

set -euo pipefail

dir="${1:?usage: $0 <dir>}"
max_glibc="${JXL_MAX_GLIBC:-2.39}"
max_macos="${JXL_MAX_MACOS:-14.0}"

if [ -z "$(ls -A "$dir" 2>/dev/null)" ]; then
  echo "error: $dir is missing or empty" >&2
  exit 1
fi

# A folder of their own, so nothing resolves through the build tree.
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
cp "$dir"/* "$work/"
work=$(cd "$work" && pwd -P)

# True when version $1 is newer than version $2.
newer_than() { [ "$1" != "$2" ] && [ "$(printf '%s\n%s\n' "$1" "$2" | sort -V | tail -n 1)" = "$1" ]; }

status=0
fail() { echo "FAIL     $*" >&2; status=1; }

case "$(uname -s)" in
  Linux)
    main="libjxl.so"
    unset LD_LIBRARY_PATH
    for f in "$work"/*; do
      name=$(basename "$f")
      deps=$(ldd "$f")
      while read -r line; do
        case "$line" in
          *"not found"*) fail "$name: $line" ;;
          *"=> /"*)
            path=$(awk '{ print $3 }' <<<"$line")
            case "$path" in
              "$work"/*) ;;
              *)
                case "$(basename "$path")" in
                  libc.so.*|libm.so.*|libstdc++.so.*|libgcc_s.so.*|libpthread.so.*|libdl.so.*|librt.so.*|ld-linux*) ;;
                  *) fail "$name: loads $path from outside its folder" ;;
                esac
                ;;
            esac
            ;;
        esac
      done <<<"$deps"

      glibc=$(objdump -T "$f" | grep -o 'GLIBC_[0-9.]*' | sed 's/GLIBC_//' | sort -V | tail -n 1 || true)
      if [ -n "$glibc" ] && newer_than "$glibc" "$max_glibc"; then
        fail "$name: needs glibc $glibc (limit $max_glibc)"
      fi
      echo "checked  $name (glibc ${glibc:-none})"
    done
    ;;

  Darwin)
    main="libjxl.dylib"
    for f in "$work"/*.dylib; do
      name=$(basename "$f")
      uses_rpath=0
      while read -r dep; do
        case "$dep" in
          @rpath/*)
            uses_rpath=1
            [ -e "$work/${dep#@rpath/}" ] || fail "$name: $dep is not in the folder"
            ;;
          /usr/lib/*|/System/Library/*) ;;
          *) fail "$name: loads $dep from outside its folder" ;;
        esac
      done < <(otool -L "$f" | tail -n +2 | awk '{ print $1 }')

      rpaths=$(otool -l "$f" | awk '/LC_RPATH/ { getline; getline; print $2 }')
      if [ "$uses_rpath" -eq 1 ] && ! grep -Fxq '@loader_path' <<<"$rpaths"; then
        fail "$name: has no @loader_path run path"
      fi
      if grep -q '^/' <<<"$rpaths"; then
        fail "$name: has an absolute run path: $(grep '^/' <<<"$rpaths" | tr '\n' ' ')"
      fi

      minos=$(otool -l "$f" | awk '/LC_BUILD_VERSION/ { found = 1 } found && $1 == "minos" { print $2; exit }')
      if [ -z "$minos" ]; then
        fail "$name: no LC_BUILD_VERSION deployment target"
      elif newer_than "$minos" "$max_macos"; then
        fail "$name: needs macOS $minos (limit $max_macos)"
      fi

      codesign --verify "$f" || fail "$name: code signature is not valid"
      echo "checked  $name (macOS ${minos:-unknown})"
    done
    ;;

  *)
    echo "error: unsupported platform $(uname -s)" >&2
    exit 1
    ;;
esac

# Let the real loader have the last word.
if command -v python3 >/dev/null 2>&1; then
  if (cd / && python3 -c 'import ctypes, sys; ctypes.CDLL(sys.argv[1]).JxlDecoderVersion()' "$work/$main"); then
    echo "loaded   $main"
  else
    fail "$main: dlopen failed"
  fi
fi

if [ "$status" -ne 0 ]; then
  echo "error: $dir is not self-contained (see pathomas/dngSharp#21)" >&2
  exit 1
fi
echo "all libraries in $dir resolve inside their own folder"
